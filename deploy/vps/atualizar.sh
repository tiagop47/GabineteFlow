#!/usr/bin/env bash
# Updates an existing installation. PostgreSQL, proxy and persistent volumes stay running.
set -Eeuo pipefail
umask 077
if [[ ${1:-} == --help ]]; then
    echo 'Uso: sudo bash deploy/vps/atualizar.sh [--sem-migracoes]'
    echo 'Compila, valida backup e atualiza apenas a aplicação e o painel Admin.'
    echo '--sem-migracoes recusa uma versão com migrations pendentes antes de interromper o serviço.'
    exit 0
fi
[[ $EUID == 0 ]] || { echo 'Execute com sudo.' >&2; exit 1; }
[[ $# == 0 || ( $# == 1 && $1 == --sem-migracoes ) ]] || { echo 'Opção inválida.' >&2; exit 1; }
directory=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
cd "$directory"
[[ -f .env && -f secrets/data-protection.pfx && -f secrets/admin-tls.pfx ]] || { echo 'Instale primeiro com instalar.sh.' >&2; exit 1; }
configuration=$(dirname -- "$(readlink -f -- .env)")
exec 9>"$configuration/.install.lock"
flock -n 9 || { echo 'Já existe uma instalação ou atualização em curso.' >&2; exit 1; }
requested_revision=${DEPLOY_REVISION:-}
set -a
. ./.env
set +a
if [[ -n $requested_revision ]]; then
    export DEPLOY_REVISION=$requested_revision
elif [[ -f $directory/../../.release-revision ]]; then
    export DEPLOY_REVISION=$(cat "$directory/../../.release-revision")
elif git_root=$(git -C "$directory" rev-parse --show-toplevel 2>/dev/null); then
    [[ -z $(git -C "$git_root" status --porcelain --untracked-files=no) ]] || {
        echo 'O checkout tem alterações locais. Use uma revisão Git limpa ou o publicador de releases.' >&2; exit 1;
    }
    export DEPLOY_REVISION=$(git -C "$git_root" rev-parse HEAD)
else
    echo 'Atualização sem revisão identificável. Use publicar.sh ou um checkout Git limpo.' >&2
    exit 1
fi
[[ $DEPLOY_REVISION =~ ^[0-9a-f]{40}$ ]] || { echo 'DEPLOY_REVISION inválida.' >&2; exit 1; }
compose=(docker compose --project-name gabineteflow-vps --env-file "$directory/.env" -f "$directory/compose.yaml")
"${compose[@]}" config --quiet
app_id=$("${compose[@]}" ps -q app)
admin_id=$("${compose[@]}" ps -q admin)
database_id=$("${compose[@]}" ps -q postgres)
[[ -n $app_id && -n $admin_id && -n $database_id ]] || { echo 'A aplicação, o painel Admin e PostgreSQL têm de estar em execução.' >&2; exit 1; }
previous_image=$(docker inspect --format '{{.Image}}' "$app_id")
previous_admin_image=$(docker inspect --format '{{.Image}}' "$admin_id")
previous_revision=$(docker inspect --format '{{range .Config.Env}}{{println .}}{{end}}' "$app_id" | sed -n 's/^Deployment__Revision=//p')
[[ $previous_image =~ ^sha256:[0-9a-f]{64}$ && $previous_admin_image =~ ^sha256:[0-9a-f]{64}$ ]] || { echo 'Imagem anterior inválida.' >&2; exit 1; }
[[ $previous_revision =~ ^[a-zA-Z0-9._-]+$ ]] || previous_revision=development
mkdir -p .local/updates
run_id=$(date -u +%Y%m%dT%H%M%SZ)-$$
state="$directory/.local/updates/$run_id.state"
rollback="$directory/.local/updates/$run_id.rollback.yaml"
stage=prepare
migration_started=false
rollout_started=false
app_paused=false
write_state() {
    printf 'revision=%s\nprevious_image=%s\nprevious_admin_image=%s\nprevious_revision=%s\nstage=%s\nmigration_started=%s\n' \
        "$DEPLOY_REVISION" "$previous_image" "$previous_admin_image" "$previous_revision" "$stage" "$migration_started" > "$state"
}
recover() {
    result=$?
    trap - ERR
    set +e
    stage=failed
    write_state
    if [[ $app_paused == true && $rollout_started == false && $migration_started == false ]]; then
        echo 'A atualização falhou antes das migrations. A retomar os contentores existentes.' >&2
        if "${compose[@]}" start app admin backup; then
            stage=resumed
            write_state
        fi
    elif [[ $rollout_started == true && $migration_started == false ]]; then
        echo 'A nova aplicação falhou. A repor a imagem anterior, sem restaurar a base de dados.' >&2
        printf 'services:\n  app:\n    image: %s\n    environment:\n      Deployment__Revision: "%s"\n  admin:\n    image: %s\n' \
            "$previous_image" "$previous_revision" "$previous_admin_image" > "$rollback"
        if "${compose[@]}" -f "$rollback" up -d --no-deps --no-build --wait --wait-timeout 120 app admin; then
            "${compose[@]}" start backup
            stage=rolled-back
            write_state
        fi
    elif [[ $migration_started == true ]]; then
        echo 'Falha após iniciar migrations: não foi reposta uma versão que possa ser incompatível com o esquema.' >&2
        echo 'Conserve a base de dados e o backup; consulte os logs antes de retomar.' >&2
    fi
    printf 'Atualização falhada. Estado: %s\n' "$state" >&2
    exit "$result"
}
trap recover ERR
write_state
echo 'A preparar a nova versão com o serviço atual ligado...'
"${compose[@]}" build app admin backup
stage=check-schema
write_state
schema_status=0
"${compose[@]}" run --rm --no-deps --no-build migrate --check-migrations || schema_status=$?
[[ $schema_status == 0 || $schema_status == 2 ]] || { echo 'Não foi possível verificar o esquema.' >&2; false; }
if [[ $schema_status == 2 && ${1:-} == --sem-migracoes ]]; then
    echo 'Há migrations pendentes; atualização recusada. O serviço atual continua ligado.' >&2
    false
fi
stage=backup
write_state
# pg_dump creates a consistent snapshot while the old application continues serving requests.
bash "$directory/backup.sh"
if [[ $schema_status == 2 ]]; then
    echo 'A aplicar migrations: pausa temporária da aplicação; PostgreSQL e proxy continuam ligados.'
    app_paused=true
    "${compose[@]}" stop --timeout 45 app admin backup
    stage=backup-quiescent
    write_state
    # Include writes completed after the live snapshot; never restore an older snapshot automatically.
    bash "$directory/backup.sh"
    stage=migrate
    migration_started=true
    write_state
    "${compose[@]}" run --rm --no-deps --no-build migrate
    "${compose[@]}" run --rm --no-deps --no-build admin-migrate
    bash "$directory/permissoes-runtime.sh"
fi
stage=rollout
rollout_started=true
write_state
"${compose[@]}" up -d --no-deps --no-build --wait --wait-timeout 120 app admin
stage=verify
write_state
verified=false
# Test installations have an internal certificate and no public DNS.
curl_tls=()
if [[ ${INSTALL_MODE:-} == teste ]]; then curl_tls=(--insecure --resolve "$DOMAIN:443:127.0.0.1"); fi
for attempt in {1..12}; do
    if response=$(curl --fail --silent --show-error --max-time 5 "${curl_tls[@]}" "https://$DOMAIN/health/live") \
        && grep -Fq "\"revision\":\"$DEPLOY_REVISION\"" <<< "$response"; then
        verified=true
        break
    fi
    sleep 2
done
[[ $verified == true ]] || { echo 'A revisão HTTP não corresponde à nova versão.' >&2; false; }
"${compose[@]}" up -d --no-deps --no-build backup
stage=complete
write_state
printf 'Atualização verificada: %s. Dados e configuração conservados.\n' "$DEPLOY_REVISION"
