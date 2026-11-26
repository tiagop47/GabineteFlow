#!/usr/bin/env bash
# Updates an existing installation. PostgreSQL, proxy and persistent volumes stay running.
set -Eeuo pipefail
umask 077
if [[ ${1:-} == --plataforma ]]; then
    directory=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
    shift
    exec bash "$directory/gf-clientes" atualizar "$@"
fi
if [[ ${1:-} == --help ]]; then
    echo 'Uso: sudo bash deploy/vps/atualizar.sh [--sem-migracoes]'
    echo 'Compila, valida backup e atualiza apenas a aplicação e o painel Admin.'
    echo '--sem-migracoes recusa uma versão com migrations pendentes antes de interromper o serviço.'
    echo '--plataforma <cliente|--todos> atualiza clientes da VPS partilhada.'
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
active_child=""
recovered=false
write_state() {
    printf 'revision=%s\nprevious_image=%s\nprevious_admin_image=%s\nprevious_revision=%s\nstage=%s\nmigration_started=%s\n' \
        "$DEPLOY_REVISION" "$previous_image" "$previous_admin_image" "$previous_revision" "$stage" "$migration_started" > "$state"
}
run_interruptible() {
    "$@" &
    active_child=$!
    local status=0
    wait "$active_child" || status=$?
    active_child=""
    return "$status"
}
recover() {
    local result=${1:-$?}
    local reason=${2:-error}
    [[ $recovered == false ]] || return 0
    recovered=true
    trap - ERR EXIT INT TERM HUP
    set +e
    if [[ -n ${active_child:-} ]]; then
        kill -TERM "$active_child" 2>/dev/null || true
        wait "$active_child" 2>/dev/null || true
        active_child=""
    fi
    stage=failed
    write_state
    if [[ $app_paused == true && $rollout_started == false && $migration_started == false ]]; then
        if [[ $reason == signal ]]; then
            echo 'A atualização foi interrompida antes das migrations. A retomar os contentores existentes.' >&2
        else
            echo 'A atualização falhou antes das migrations. A retomar os contentores existentes.' >&2
        fi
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
on_exit() {
    local result=$?
    if [[ $recovered == false && $stage != complete ]]; then
        recover "$result" error
    fi
}
trap 'recover $? error' ERR
trap on_exit EXIT
trap 'recover 130 signal' INT
trap 'recover 143 signal' TERM
trap 'recover 129 signal' HUP
write_state
echo 'A preparar a nova versão com o serviço atual ligado...'
"${compose[@]}" build app admin backup
stage=check-schema
write_state
schema_status=0
"${compose[@]}" run --rm --no-deps migrate --check-migrations || schema_status=$?
[[ $schema_status == 0 || $schema_status == 2 ]] || { echo 'Não foi possível verificar o esquema.' >&2; false; }
if [[ $schema_status == 2 && ${1:-} == --sem-migracoes ]]; then
    echo 'Há migrations pendentes; atualização recusada. O serviço atual continua ligado.' >&2
    false
fi
stage=backup
write_state
# pg_dump creates a consistent snapshot while the old application continues serving requests.
run_interruptible bash "$directory/backup.sh"
if [[ $schema_status == 2 ]]; then
    echo 'A aplicar migrations: pausa temporária da aplicação; PostgreSQL e proxy continuam ligados.'
    app_paused=true
    run_interruptible "${compose[@]}" stop --timeout 45 app admin backup
    stage=backup-quiescent
    write_state
    # Include writes completed after the live snapshot; never restore an older snapshot automatically.
    run_interruptible bash "$directory/backup.sh"
    stage=migrate
    migration_started=true
    write_state
    run_interruptible "${compose[@]}" run --rm --no-deps migrate
    run_interruptible "${compose[@]}" run --rm --no-deps admin-migrate
    run_interruptible bash "$directory/permissoes-runtime.sh"
fi
stage=rollout
rollout_started=true
write_state
run_interruptible "${compose[@]}" up -d --no-deps --no-build --wait --wait-timeout 120 app admin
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
cleanup_images() {
    local service revision app_revision admin_revision
    # Build labels are explicit in compose.yaml; never assume container labels exist on images.
    app_revision=$(docker image inspect --format '{{index .Config.Labels "pt.gabineteflow.revision"}}' "$previous_image") || return 1
    admin_revision=$(docker image inspect --format '{{index .Config.Labels "pt.gabineteflow.revision"}}' "$previous_admin_image") || return 1
    for service in app admin backup; do
        local prune=(image prune --all --force --filter label=pt.gabineteflow.project=gabineteflow-vps --filter "label=pt.gabineteflow.service=$service" --filter until=168h)
        case "$service" in
            app) revision=$app_revision ;;
            admin) revision=$admin_revision ;;
            backup) revision="" ;;
        esac
        # Multiple negated label filters would protect only images matching all of them.
        if [[ $revision =~ ^[a-zA-Z0-9._-]+$ ]]; then
            prune+=(--filter "label!=pt.gabineteflow.revision=$revision")
        fi
        # Keep each previous revision even when built more than a week ago; Docker also keeps images in use.
        docker "${prune[@]}" || return 1
    done
}
# Cache pruning is daemon-wide, without a reliable project label filter: leave other builds untouched.
cleanup_images || echo 'Aviso: limpeza de imagens não concluída; a atualização continua verificada.' >&2
printf 'Atualização verificada: %s. Dados e configuração conservados.\n' "$DEPLOY_REVISION"
