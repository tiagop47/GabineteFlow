#!/usr/bin/env bash
# Exercised with a fake Docker CLI in an isolated container; never touches a live installation.
set -Eeuo pipefail
[[ ${GF_PUBLISH_TEST_CONTAINER:-} == 1 ]] || exit 1
mkdir -p /tmp/update-tests/bin
cat > /tmp/update-tests/bin/docker <<'DOCKER'
#!/usr/bin/env bash
set -Eeuo pipefail
if [[ $1 == version ]]; then printf '%s\n' "${DOCKER_ENGINE_VERSION:-28.1.1}"; exit 0; fi
if [[ $1 == image ]]; then
    shift
    case "$1" in
        inspect)
            [[ ${FAIL_CLEANUP_INSPECT:-0} != 1 ]] || exit 1
            [[ $* == *'pt.gabineteflow.revision'* ]] || exit 96
            if [[ ${UNLABELED_IMAGES:-0} == 1 ]]; then printf '<no value>\n'; exit 0; fi
            if [[ ${LOCAL_IMAGES:-0} == 1 ]]; then printf 'local\n'; exit 0; fi
            if [[ ${@: -1} == "sha256:$(printf '%064d' 3)" ]]; then
                printf '%040d\n' 3
            else
                printf '%040d\n' 1
            fi
            ;;
        prune)
            service="" revision=""
            case "$*" in
                *'label=pt.gabineteflow.service=app '*) service=app; revision=$(printf '%040d' 1) ;;
                *'label=pt.gabineteflow.service=admin '*) service=admin; revision=$(printf '%040d' 3) ;;
                *'label=pt.gabineteflow.service=backup '*) service=backup ;;
                *) exit 97 ;;
            esac
            if [[ ${LOCAL_IMAGES:-0} == 1 && $service != backup ]]; then revision=local; fi
            if [[ ${UNLABELED_IMAGES:-0} == 1 ]]; then revision=""; fi
            expected="prune --all --force --filter label=pt.gabineteflow.project=gabineteflow-vps --filter label=pt.gabineteflow.service=$service --filter until=168h"
            [[ -z $revision ]] || expected+=" --filter label!=pt.gabineteflow.revision=$revision"
            [[ $* == "$expected" ]] || exit 97
            grep -q '^stage=complete$' "$TEST_DIRECTORY"/deploy/vps/.local/updates/*.state || exit 98
            echo "prune-$service" >> "$TEST_LOG"
            [[ ${FAIL_PRUNE:-0} != 1 ]]
            ;;
        *) exit 99 ;;
    esac
    exit 0
fi
if [[ $1 == inspect ]]; then
    if [[ $3 == *'GF_DELIVERY_OVERRIDE=Off'* ]]; then
        if [[ $TEST_DIRECTORY == */legacy-restore-hold ]]; then printf Off; fi
    elif [[ $3 == '{{.Image}}' ]]; then
        if [[ ${@: -1} == admin-id ]]; then printf 'sha256:%064d\n' 3; else printf 'sha256:%064d\n' 1; fi
    else
        if [[ $TEST_DIRECTORY == */legacy-restore-hold ]]; then printf 'GF_DELIVERY_OVERRIDE=Off\n'; fi
        printf 'Deployment__Revision=%040d\n' 1
    fi
    exit 0
fi
[[ $1 == compose ]] || exit 90
shift
rollback=false
while [[ $1 == --project-name || $1 == --env-file || $1 == -f ]]; do
    [[ $2 != *.rollback.yaml ]] || rollback=true
    shift 2
done
action=$1
shift
case "$action" in
    config) echo config >> "$TEST_LOG" ;;
    ps)
        service=${@: -1}
        # docker compose ps -q hides stopped containers; stopped-services emulates the state left
        # by `stop app admin backup` until `start`/`up` brings the services back.
        if [[ $1 != -a && $1 != -aq && $1 != --all && $service != postgres && -f $TEST_DIRECTORY/stopped-services ]]; then
            exit 0
        fi
        printf '%s-id\n' "$service"
        ;;
    build) echo build >> "$TEST_LOG"; [[ ${FAIL_BUILD:-0} != 1 ]] ;;
    run)
        if [[ ${@: -1} == --check-migrations ]]; then
            echo check >> "$TEST_LOG"
            exit "${SCHEMA_STATUS:-0}"
        fi
        if [[ ${@: -1} == admin-migrate ]]; then
            echo admin-migrate >> "$TEST_LOG"
            [[ ${FAIL_ADMIN_MIGRATION:-0} != 1 ]]
            exit 0
        fi
        [[ ${@: -1} == migrate ]] || exit 91
        echo migrate >> "$TEST_LOG"
        printf 'new-schema\n' > "$TEST_DIRECTORY/schema"
        [[ ${FAIL_MIGRATION:-0} != 1 ]]
        if [[ ${SIGNAL_TERM_ON_MIGRATE:-0} == 1 ]]; then kill -TERM "$PPID"; fi
        ;;
    stop)
        [[ $* == '--timeout 45 app admin backup' ]] || exit 92
        if [[ $TEST_DIRECTORY == */pause-* ]]; then
            grep -q '^GF_DELIVERY_OVERRIDE=Off$' "$TEST_DIRECTORY/deploy/vps/.env" || exit 89
            /bin/sleep 1.1
            date -u +%Y-%m-%dT%H:%M:%SZ > "$TEST_DIRECTORY/stopped-at"
            [[ $TEST_DIRECTORY != */pause-stop-fails ]] || exit 1
            [[ $TEST_DIRECTORY != */pause-still-running ]] || exit 0
        fi
        echo stop-app >> "$TEST_LOG"
        touch "$TEST_DIRECTORY/stopped-services"
        ;;
    start)
        if [[ $* == backup ]]; then
            echo start-backup >> "$TEST_LOG"
        elif [[ $* == 'app admin backup' ]]; then
            echo start-existing >> "$TEST_LOG"
            rm -f "$TEST_DIRECTORY/stopped-services"
        else
            exit 93
        fi
        ;;
    up)
        if [[ ${*: -2} == 'app admin' ]]; then
            rm -f "$TEST_DIRECTORY/stopped-services"
            if [[ $rollback == true ]]; then
                echo rollback >> "$TEST_LOG"
                printf old > "$TEST_DIRECTORY/active"
            else
                if [[ $TEST_DIRECTORY == */restore-hold || $TEST_DIRECTORY == */legacy-restore-hold ]]; then
                    [[ $GF_DELIVERY_OVERRIDE == Off && $GF_SMS_RESTORE_BLOCK_THROUGH =~ ^[0-9]{4}- ]]
                fi
                echo up-app >> "$TEST_LOG"
                printf new > "$TEST_DIRECTORY/active"
                [[ ${SIGNAL_TERM_ON_ROLLOUT:-0} != 1 ]] || kill -TERM "$PPID"
                [[ ${FAIL_ROLLOUT:-0} != 1 ]]
            fi
        elif [[ ${@: -1} == backup ]]; then
            echo up-backup >> "$TEST_LOG"
        else
            echo 'Unexpected service recreation.' >&2; exit 94
        fi
        ;;
    *) echo "Forbidden Docker operation: $action" >&2; exit 95 ;;
esac
DOCKER
cat > /tmp/update-tests/bin/curl <<'CURL'
#!/usr/bin/env bash
if [[ ${FAIL_VERIFY:-0} == 1 ]]; then
    echo '{"revision":"wrong"}'
else
    printf '{"revision":"%s"}\n' "$DEPLOY_REVISION"
fi
CURL
printf '#!/usr/bin/env bash\nexit 0\n' > /tmp/update-tests/bin/sleep
cat > /tmp/update-tests/bin/mv <<'MV'
#!/usr/bin/env bash
if [[ ${FAIL_MV:-0} == 1 && ${*: -1} == *.env ]]; then exit 1; fi
for real in /usr/bin/mv /bin/mv; do
    if [[ -x $real ]]; then exec "$real" "$@"; fi
done
exit 127
MV
chmod +x /tmp/update-tests/bin/*
export PATH="/tmp/update-tests/bin:$PATH"

run_case() {
    local name=$1 expected=$2
    shift 2
    export TEST_DIRECTORY="/tmp/update-tests/$name"
    export TEST_LOG="$TEST_DIRECTORY/events"
    mkdir -p "$TEST_DIRECTORY/deploy/vps/secrets" "$TEST_DIRECTORY/deploy/vps/.local"
    cp /source/deploy/vps/atualizar.sh "$TEST_DIRECTORY/deploy/vps/"
    cp /source/deploy/vps/compose.yaml "$TEST_DIRECTORY/deploy/vps/"
    printf 'DOMAIN=review.invalid\n%s' "${ENV_LINES:-}" > "$TEST_DIRECTORY/deploy/vps/.env"
    if [[ $name == restore-hold ]]; then
        cp /source/deploy/vps/pausar-restauro.sh "$TEST_DIRECTORY/deploy/vps/"
        bash "$TEST_DIRECTORY/deploy/vps/pausar-restauro.sh" >/dev/null
    fi
    printf certificate > "$TEST_DIRECTORY/deploy/vps/secrets/data-protection.pfx"
    printf certificate > "$TEST_DIRECTORY/deploy/vps/secrets/admin-tls.pfx"
    printf 'patient=kept;appointments=kept;payments=kept\n' > "$TEST_DIRECTORY/data"
    cat > "$TEST_DIRECTORY/deploy/vps/backup.sh" <<'BACKUP'
#!/usr/bin/env bash
set -Eeuo pipefail
count_file="$TEST_DIRECTORY/backup.count"
count=0
[[ ! -f $count_file ]] || count=$(cat "$count_file")
count=$((count + 1))
printf '%s' "$count" > "$count_file"
echo backup >> "$TEST_LOG"
[[ ${FAIL_BACKUP:-0} != 1 ]]
if [[ ${FAIL_FINAL_BACKUP:-0} == 1 ]] && grep -q '^stop-app$' "$TEST_LOG"; then exit 1; fi
if [[ ${SIGNAL_TERM_ON_BACKUP:-0} == 1 && $count == 2 ]]; then kill -TERM "$PPID"; fi
BACKUP
    printf '#!/usr/bin/env bash\necho permissions >> "$TEST_LOG"\n' > "$TEST_DIRECTORY/deploy/vps/permissoes-runtime.sh"
    : > "$TEST_LOG"
    local before
    before=$(sha256sum "$TEST_DIRECTORY/data")
    local status=0
    if [[ $name == locked ]]; then
        flock "$TEST_DIRECTORY/deploy/vps/.install.lock" env DEPLOY_REVISION=0000000000000000000000000000000000000002 \
            bash "$TEST_DIRECTORY/deploy/vps/atualizar.sh" > "$TEST_DIRECTORY/output" 2>&1 || status=$?
    elif [[ $name == refuse-migrations ]]; then
        env DEPLOY_REVISION=0000000000000000000000000000000000000002 "$@" \
            bash "$TEST_DIRECTORY/deploy/vps/atualizar.sh" --sem-migracoes > "$TEST_DIRECTORY/output" 2>&1 || status=$?
    else
        env DEPLOY_REVISION=0000000000000000000000000000000000000002 "$@" \
            bash "$TEST_DIRECTORY/deploy/vps/atualizar.sh" > "$TEST_DIRECTORY/output" 2>&1 || status=$?
    fi
    if [[ ( $expected == success && $status != 0 ) || ( $expected == failure && $status == 0 ) ]]; then
        cat "$TEST_DIRECTORY/output" >&2
        echo "Unexpected result: $name ($status)" >&2; exit 1
    fi
    if [[ $expected == failure ]]; then ! grep -q '^prune-' "$TEST_LOG"; fi
    [[ $(sha256sum "$TEST_DIRECTORY/data") == "$before" ]]
}
# Effective value after every appended line, as bash and Compose read the file.
persisted() { (set -a; . "$TEST_DIRECTORY/deploy/vps/.env"; printf '%s' "${!1:-}"); }
full_instant='^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z$'

run_case legacy-restore-hold success
run_case restore-hold success
# Repeated holds replace the lines: exactly one pause and one limit may remain.
for held_case in legacy-restore-hold restore-hold; do
    TEST_DIRECTORY="/tmp/update-tests/$held_case"
    [[ $(grep -c '^GF_DELIVERY_OVERRIDE=Off$' "$TEST_DIRECTORY/deploy/vps/.env") == 1 ]]
    [[ $(grep -c '^GF_SMS_RESTORE_BLOCK_THROUGH=' "$TEST_DIRECTORY/deploy/vps/.env") == 1 ]]
done
# A run interrupted between the two writes left the pause without its limit.
ENV_LINES=$'GF_DELIVERY_OVERRIDE=Off\n' run_case half-hold/legacy-restore-hold success
[[ $(persisted GF_SMS_RESTORE_BLOCK_THROUGH) =~ $full_instant ]]
TEST_DIRECTORY=/tmp/update-tests/half-hold/legacy-restore-hold
[[ $(grep -c '^GF_DELIVERY_OVERRIDE=Off$' "$TEST_DIRECTORY/deploy/vps/.env") == 1 ]]
[[ $(grep -c '^GF_SMS_RESTORE_BLOCK_THROUGH=' "$TEST_DIRECTORY/deploy/vps/.env") == 1 ]]
ENV_LINES=$'GF_DELIVERY_OVERRIDE=Off\n' run_case half-hold-new-containers success
[[ $(persisted GF_SMS_RESTORE_BLOCK_THROUGH) =~ $full_instant ]]
TEST_DIRECTORY=/tmp/update-tests/half-hold-new-containers
[[ $(grep -c '^GF_DELIVERY_OVERRIDE=Off$' "$TEST_DIRECTORY/deploy/vps/.env") == 1 ]]
[[ $(grep -c '^GF_SMS_RESTORE_BLOCK_THROUGH=' "$TEST_DIRECTORY/deploy/vps/.env") == 1 ]]
# The running backup container mounts .env as a single file: it is recreated so it never keeps
# reading the replaced inode, before the rest of the update continues.
[[ $(sed -n '2p' "$TEST_DIRECTORY/events") == up-backup ]]
# A partial instant would be completed with the current day: keep the pause and write a full one.
ENV_LINES=$'GF_SMS_RESTORE_BLOCK_THROUGH=07:00\n' run_case partial-limit success
[[ $(persisted GF_SMS_RESTORE_BLOCK_THROUGH) =~ $full_instant && $(persisted GF_DELIVERY_OVERRIDE) == Off ]]
TEST_DIRECTORY=/tmp/update-tests/partial-limit
[[ $(grep -c '^GF_DELIVERY_OVERRIDE=Off$' "$TEST_DIRECTORY/deploy/vps/.env") == 1 ]]
[[ $(grep -c '^GF_SMS_RESTORE_BLOCK_THROUGH=' "$TEST_DIRECTORY/deploy/vps/.env") == 1 ]]
grep -q 'pausa de envios persistida' "$TEST_DIRECTORY/output"
ENV_LINES=$'GF_DELIVERY_OVERRIDE=Off\nGF_SMS_RESTORE_BLOCK_THROUGH=2026-01-01T08:00:00+01:00\n' run_case complete-hold success
[[ $(persisted GF_SMS_RESTORE_BLOCK_THROUGH) == 2026-01-01T08:00:00+01:00 ]]
TEST_DIRECTORY=/tmp/update-tests/complete-hold
[[ $(grep -c '^GF_DELIVERY_OVERRIDE=Off$' "$TEST_DIRECTORY/deploy/vps/.env") == 1 ]]
[[ $(grep -c '^GF_SMS_RESTORE_BLOCK_THROUGH=' "$TEST_DIRECTORY/deploy/vps/.env") == 1 ]]
# A failed hold write removes the staged copy: it holds secrets and must not linger in deploy/vps.
ENV_LINES=$'GF_DELIVERY_OVERRIDE=Off\n' run_case hold-write-fails failure FAIL_MV=1
[[ -z $(find "$TEST_DIRECTORY/deploy/vps" -mindepth 1 -maxdepth 1 -name '.env.*' -print -quit) ]]

# The manual restore pause stops the sender and only then fixes the limit.
prepare_pause() {
    export TEST_DIRECTORY="/tmp/update-tests/$1"
    export TEST_LOG="$TEST_DIRECTORY/events"
    mkdir -p "$TEST_DIRECTORY/deploy/vps"
    cp /source/deploy/vps/pausar-restauro.sh /source/deploy/vps/compose.yaml "$TEST_DIRECTORY/deploy/vps/"
    printf 'DOMAIN=review.invalid\n' > "$TEST_DIRECTORY/deploy/vps/.env"
    : > "$TEST_LOG"
}
prepare_pause pause-order
bash "$TEST_DIRECTORY/deploy/vps/pausar-restauro.sh" >/dev/null
[[ -f $TEST_DIRECTORY/stopped-services ]]
[[ ! $(persisted GF_SMS_RESTORE_BLOCK_THROUGH) < $(cat "$TEST_DIRECTORY/stopped-at") ]]
for case_name in pause-stop-fails pause-still-running; do
    prepare_pause "$case_name"
    if bash "$TEST_DIRECTORY/deploy/vps/pausar-restauro.sh" > "$TEST_DIRECTORY/output" 2>&1; then exit 1; fi
    [[ $(persisted GF_DELIVERY_OVERRIDE) == Off && $(persisted GF_SMS_RESTORE_BLOCK_THROUGH) =~ $full_instant ]]
done
# A repeated pause still leaves one line of each key.
export TEST_DIRECTORY=/tmp/update-tests/pause-order
bash "$TEST_DIRECTORY/deploy/vps/pausar-restauro.sh" >/dev/null
[[ $(grep -c '^GF_DELIVERY_OVERRIDE=Off$' "$TEST_DIRECTORY/deploy/vps/.env") == 1 ]]
[[ $(grep -c '^GF_SMS_RESTORE_BLOCK_THROUGH=' "$TEST_DIRECTORY/deploy/vps/.env") == 1 ]]

run_case patch success
! grep -Eq '^(stop-app|migrate|permissions|rollback)$' "$TEST_LOG"
[[ $(grep -c '^backup$' "$TEST_LOG") == 1 ]]
grep -q '^up-app$' "$TEST_LOG"
[[ $(paste -sd, "$TEST_LOG") == config,build,check,backup,up-app,up-backup,prune-app,prune-admin,prune-backup ]]

# Engines before 28 expose loopback-published ports to the L2 segment: refuse before touching anything.
run_case old-docker failure DOCKER_ENGINE_VERSION=27.5.1
grep -q 'Docker Engine 28' "$TEST_DIRECTORY/output"

run_case migration success SCHEMA_STATUS=2
[[ $(grep -c '^backup$' "$TEST_LOG") == 2 ]]
grep -q '^stop-app$' "$TEST_LOG"
grep -q '^migrate$' "$TEST_LOG"
grep -q '^permissions$' "$TEST_LOG"
[[ $(paste -sd, "$TEST_LOG") == config,build,check,backup,stop-app,backup,migrate,admin-migrate,permissions,up-app,up-backup,prune-app,prune-admin,prune-backup ]]

for case_name in build backup schema refuse-migrations; do
    case "$case_name" in
        build) setting=FAIL_BUILD=1 ;;
        backup) setting=FAIL_BACKUP=1 ;;
        schema) setting=SCHEMA_STATUS=3 ;;
        refuse-migrations) setting=SCHEMA_STATUS=2 ;;
    esac
    run_case "$case_name" failure "$setting"
    ! grep -Eq '^(stop-app|migrate|up-app|rollback)$' "$TEST_LOG"
done
run_case final-backup failure SCHEMA_STATUS=2 FAIL_FINAL_BACKUP=1
grep -q '^start-existing$' "$TEST_LOG"
! grep -q '^migrate$' "$TEST_LOG"

run_case failed-migration failure SCHEMA_STATUS=2 FAIL_MIGRATION=1
grep -q '^migrate$' "$TEST_LOG"
! grep -Eq '^(up-app|rollback)$' "$TEST_LOG"
[[ $(cat "$TEST_DIRECTORY/schema") == new-schema ]]

run_case failed-admin-migration failure SCHEMA_STATUS=2 FAIL_ADMIN_MIGRATION=1
grep -q '^admin-migrate$' "$TEST_LOG"
! grep -Eq '^(permissions|up-app|rollback)$' "$TEST_LOG"

run_case rollout failure FAIL_ROLLOUT=1
grep -q '^rollback$' "$TEST_LOG"
# The panel returns to its previous image together with the API.
grep -q '^  admin:$' "$TEST_DIRECTORY"/deploy/vps/.local/updates/*.rollback.yaml
run_case verify failure FAIL_VERIFY=1
grep -q '^rollback$' "$TEST_LOG"
run_case rollout-after-migration failure SCHEMA_STATUS=2 FAIL_ROLLOUT=1
! grep -q '^rollback$' "$TEST_LOG"

# Signals take the same per-phase recovery as errors: SIGTERM during the quiescent backup restarts
# the previous containers; SIGTERM once migrations started keeps the installation down for resume.
run_case signal-term failure SCHEMA_STATUS=2 SIGNAL_TERM_ON_BACKUP=1
grep -q '^stop-app$' "$TEST_LOG"
grep -q '^start-existing$' "$TEST_LOG"
! grep -q '^migrate$' "$TEST_LOG"
grep -q '^stage=resumed$' "$TEST_DIRECTORY"/deploy/vps/.local/updates/*.state
grep -q '^migration_started=false$' "$TEST_DIRECTORY"/deploy/vps/.local/updates/*.state

run_case signal-term-migration failure SCHEMA_STATUS=2 SIGNAL_TERM_ON_MIGRATE=1
grep -q '^migrate$' "$TEST_LOG"
! grep -Eq '^(start-existing|start-backup|rollback|up-app|admin-migrate)$' "$TEST_LOG"
grep -q '^migration_started=true$' "$TEST_DIRECTORY"/deploy/vps/.local/updates/*.state
grep -q 'Retome com: sudo bash' "$TEST_DIRECTORY/output"

# Resume: the rerun on the installation stopped by the interrupted migration must inspect the
# stopped containers (ps -a), complete both migration streams and runtime grants, and verify.
export TEST_DIRECTORY=/tmp/update-tests/signal-term-migration
export TEST_LOG="$TEST_DIRECTORY/events"
: > "$TEST_LOG"
resume_status=0
env DEPLOY_REVISION=0000000000000000000000000000000000000002 SCHEMA_STATUS=2 \
    bash "$TEST_DIRECTORY/deploy/vps/atualizar.sh" > "$TEST_DIRECTORY/resume-output" 2>&1 || resume_status=$?
if [[ $resume_status != 0 ]]; then
    cat "$TEST_DIRECTORY/resume-output" >&2
    echo "Resume falhou ($resume_status)" >&2
    exit 1
fi
[[ $(paste -sd, "$TEST_LOG") == config,build,check,backup,stop-app,backup,migrate,admin-migrate,permissions,up-app,up-backup,prune-app,prune-admin,prune-backup ]]
[[ ! -e $TEST_DIRECTORY/stopped-services ]]
grep -q '^stage=complete$' "$TEST_DIRECTORY"/deploy/vps/.local/updates/*.state

# A signal after the new API started still takes the post-migration recovery: the services the
# message claims are stopped must actually be stopped.
run_case signal-term-rollout failure SCHEMA_STATUS=2 SIGNAL_TERM_ON_ROLLOUT=1
grep -q '^up-app$' "$TEST_LOG"
[[ -f $TEST_DIRECTORY/stopped-services ]] || { echo 'servicos nao ficaram parados apos o sinal' >&2; exit 1; }
up_line=$(grep -n '^up-app$' "$TEST_LOG" | cut -d: -f1)
stop_line=$(grep -n '^stop-app$' "$TEST_LOG" | tail -n 1 | cut -d: -f1)
(( stop_line > up_line )) || { echo 'o stop nao aconteceu depois do arranque da nova API' >&2; exit 1; }
! grep -Eq '^(up-backup|prune-|rollback|start-existing|start-backup)$' "$TEST_LOG"
grep -q '^migration_started=true$' "$TEST_DIRECTORY"/deploy/vps/.local/updates/*.state
grep -q 'ficam parados' "$TEST_DIRECTORY/output"

# Stopped after the migrations and before the grants: the rerun finds the schema current, grants anyway
# and never brings back an image older than the schema.
rerun() {
    : > "$TEST_LOG"
    env DEPLOY_REVISION=0000000000000000000000000000000000000002 SCHEMA_STATUS=0 "$@" \
        bash "$TEST_DIRECTORY/deploy/vps/atualizar.sh" > "$TEST_DIRECTORY/output" 2>&1
}
run_case interrupted-then-current failure SCHEMA_STATUS=2 SIGNAL_TERM_ON_MIGRATE=1
if rerun FAIL_VERIFY=1; then exit 1; fi
grep -q '^permissions$' "$TEST_LOG"
! grep -Eq '^(rollback|start-existing|migrate)$' "$TEST_LOG"
[[ -f $TEST_DIRECTORY/stopped-services ]]
if rerun FAIL_BACKUP=1; then exit 1; fi
! grep -Eq '^(rollback|start-existing|up-app)$' "$TEST_LOG"
grep -q 'ainda não foi verificada' "$TEST_DIRECTORY/output"
rerun
[[ $(paste -sd, "$TEST_LOG") == config,build,check,backup,permissions,up-app,up-backup,prune-app,prune-admin,prune-backup ]]
# Once verified, the next update is an ordinary one again.
if rerun FAIL_VERIFY=1; then exit 1; fi
grep -q '^rollback$' "$TEST_LOG"
! grep -q '^permissions$' "$TEST_LOG"

run_case locked failure
[[ ! -s $TEST_LOG ]]
run_case failed-prune success FAIL_PRUNE=1
grep -q '^prune-app$' "$TEST_LOG"
grep -q '^stage=complete$' "$TEST_DIRECTORY"/deploy/vps/.local/updates/*.state
grep -q 'Aviso: limpeza' "$TEST_DIRECTORY/output"
run_case failed-cleanup-inspect success FAIL_CLEANUP_INSPECT=1
! grep -q '^prune-' "$TEST_LOG"
grep -q 'Aviso: limpeza' "$TEST_DIRECTORY/output"
run_case local-images success LOCAL_IMAGES=1
[[ $(grep -c '^prune-' "$TEST_LOG") == 3 ]]
run_case unlabeled-images success UNLABELED_IMAGES=1
[[ $(grep -c '^prune-' "$TEST_LOG") == 3 ]]
echo 'Atualizador: 33 cenários verificados; PostgreSQL/proxy/volumes nunca parados ou removidos.'
