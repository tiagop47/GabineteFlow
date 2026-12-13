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
# Full date, time and explicit offset: anything shorter would be completed with the day it is read.
complete_instant() {
    [[ $1 =~ ^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]{1,7})?(Z|[+-][0-9]{2}:[0-9]{2})$ ]] &&
        date -d "$1" >/dev/null 2>&1
}
# Pause and planning block are replaced in one rename, so an interruption never leaves only one of them.
persist_restore_hold() {
    local target staged
    target=$(readlink -f -- .env)
    staged=$(mktemp "$target.XXXXXX")
    # Earlier lines for the same keys are dropped: repeated runs must leave exactly one of each.
    # The staged copy holds secrets: it must not survive a failed write.
    if ! {
        sed -e '/^GF_DELIVERY_OVERRIDE=/d' -e '/^GF_SMS_RESTORE_BLOCK_THROUGH=/d' "$target" > "$staged" &&
            chmod --reference="$target" "$staged" &&
            printf '\nGF_DELIVERY_OVERRIDE=Off\nGF_SMS_RESTORE_BLOCK_THROUGH=%s\n' "$1" >> "$staged" &&
            mv -f -- "$staged" "$target"
    }; then
        rm -f -- "$staged"
        return 1
    fi
    echo 'Aviso: pausa de envios persistida no .env; o serviço só a remove depois de reconciliar o restauro.' >&2
    # backup mounts ./.env as a single file: a running container would keep reading the replaced inode.
    if [[ -n $("${compose[@]}" ps -q backup) ]]; then
        "${compose[@]}" up -d --no-deps --no-build --force-recreate backup
    fi
    export GF_DELIVERY_OVERRIDE=Off GF_SMS_RESTORE_BLOCK_THROUGH=$1
}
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
# Engines before 28 let hosts on the same L2 segment reach ports published on 127.0.0.1 (Admin, PostgreSQL).
docker_version=$(docker version --format '{{.Server.Version}}')
[[ $docker_version =~ ^([0-9]+)\. && ${BASH_REMATCH[1]} -ge 28 ]] ||
    { echo "É necessário Docker Engine 28 ou posterior (instalado: ${docker_version:-desconhecido})." >&2; exit 1; }
compose=(docker compose --project-name gabineteflow-vps --env-file "$directory/.env" -f "$directory/compose.yaml")
"${compose[@]}" config --quiet
# ps -q lists only running containers: after a failed update app/admin stay stopped, so the
# inspection uses ps -a and the rerun resumes like a fresh update on the same revision.
app_id=$("${compose[@]}" ps -a -q app)
admin_id=$("${compose[@]}" ps -a -q admin)
database_id=$("${compose[@]}" ps -q postgres)
[[ -n $app_id && -n $admin_id ]] || { echo 'A aplicação e o painel Admin têm de existir.' >&2; exit 1; }
[[ -n $database_id ]] || { echo 'O PostgreSQL tem de estar em execução.' >&2; exit 1; }
# Preserve holds created by the older one-command manual restore procedure. The pause and its limit are
# checked apart: an earlier interrupted run may have left only the pause.
app_env=$(docker inspect --format '{{range .Config.Env}}{{println .}}{{end}}' "$app_id")
previous_delivery=$(sed -n 's/^GF_DELIVERY_OVERRIDE=//p' <<< "$app_env" | tail -n 1)
delivery_env=${GF_DELIVERY_OVERRIDE:-}
restore_limit=${GF_SMS_RESTORE_BLOCK_THROUGH:-}
held=false
# The backend honours the override in any casing: "off" still pauses sends.
if [[ ${previous_delivery,,} == off || ${delivery_env,,} == off ]]; then held=true; fi
# A malformed limit cannot be trusted: keep sends paused.
if [[ -n $restore_limit ]] && ! complete_instant "$restore_limit"; then held=true; fi
if [[ $held == true ]]; then
    if ! complete_instant "$restore_limit"; then
        persist_restore_hold "$(date -u +%Y-%m-%dT%H:%M:%SZ)"
    elif [[ ${delivery_env,,} != off ]]; then
        persist_restore_hold "$restore_limit"
    fi
fi
previous_image=$(docker inspect --format '{{.Image}}' "$app_id")
previous_admin_image=$(docker inspect --format '{{.Image}}' "$admin_id")
previous_revision=$(sed -n 's/^Deployment__Revision=//p' <<< "$app_env")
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
# Kept beside .env, across releases, from the first migration until an update is verified. While it
# exists the previous images may not match the schema and the runtime grants may be missing.
schema_marker="$configuration/.schema-change-pending"
schema_changed=false
if [[ -e $schema_marker ]]; then schema_changed=true; fi
write_state() {
    printf 'revision=%s\nprevious_image=%s\nprevious_admin_image=%s\nprevious_revision=%s\nstage=%s\nmigration_started=%s\nrollout_started=%s\napp_paused=%s\n' \
        "$DEPLOY_REVISION" "$previous_image" "$previous_admin_image" "$previous_revision" "$stage" \
        "$migration_started" "$rollout_started" "$app_paused" > "$state"
}
recover() {
    local result=$?
    result=${1:-$result}
    trap - ERR HUP INT TERM
    set +e
    stage=failed
    write_state
    if [[ $app_paused == true && $rollout_started == false && $migration_started == false && $schema_changed == false ]]; then
        echo 'A atualização falhou antes das migrations. A retomar os contentores existentes.' >&2
        if "${compose[@]}" start app admin backup; then
            stage=resumed
            write_state
        fi
    elif [[ $rollout_started == true && $migration_started == false && $schema_changed == false ]]; then
        echo 'A nova aplicação falhou. A repor a imagem anterior, sem restaurar a base de dados.' >&2
        printf 'services:\n  app:\n    image: %s\n    environment:\n      Deployment__Revision: "%s"\n  admin:\n    image: %s\n' \
            "$previous_image" "$previous_revision" "$previous_admin_image" > "$rollback"
        if "${compose[@]}" -f "$rollback" up -d --no-deps --no-build --wait --wait-timeout 120 app admin; then
            "${compose[@]}" start backup
            stage=rolled-back
            write_state
        fi
    elif [[ $migration_started == true || $rollout_started == true || $app_paused == true ]]; then
        # The recovery below promises stopped services: make it true even when the failure or
        # signal arrived after the new API had already started.
        if ! "${compose[@]}" stop --timeout 45 app admin backup; then
            echo 'Aviso: não foi possível parar a aplicação, o painel e o backup.' >&2
        fi
        echo 'Falha após iniciar migrations: não foi reposta uma versão que possa ser incompatível com o esquema.' >&2
        echo 'Os serviços ficam parados. Estado: '$state >&2
        echo 'Conserve a base de dados e o backup; verifique o esquema e os logs antes de retomar.' >&2
        echo "Retome com: sudo bash $directory/atualizar.sh" >&2
    elif [[ $schema_changed == true ]]; then
        echo 'Uma atualização anterior alterou o esquema e ainda não foi verificada.' >&2
        echo "Retome com: sudo bash $directory/atualizar.sh" >&2
    fi
    printf 'Atualização falhada. Estado: %s\n' "$state" >&2
    exit "$result"
}
trap recover ERR
# Signals take the same per-phase recovery: before migrations the previous containers restart,
# after they started the installation stays down until the schema is checked and the update rerun.
trap 'recover 129' HUP
trap 'recover 130' INT
trap 'recover 143' TERM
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
    : > "$schema_marker"
    migration_started=true
    write_state
    "${compose[@]}" run --rm --no-deps migrate
    "${compose[@]}" run --rm --no-deps admin-migrate
fi
# An interrupted run may have migrated without granting: the grants are idempotent.
if [[ $migration_started == true || $schema_changed == true ]]; then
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
rm -f -- "$schema_marker"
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
