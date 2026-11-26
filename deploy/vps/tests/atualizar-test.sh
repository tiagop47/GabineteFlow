#!/usr/bin/env bash
# Exercised with a fake Docker CLI in an isolated container; never touches a live installation.
set -Eeuo pipefail
[[ ${GF_PUBLISH_TEST_CONTAINER:-} == 1 ]] || exit 1
mkdir -p /tmp/update-tests/bin
cat > /tmp/update-tests/bin/docker <<'DOCKER'
#!/usr/bin/env bash
set -Eeuo pipefail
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
    if [[ $3 == '{{.Image}}' ]]; then
        if [[ ${@: -1} == admin-id ]]; then printf 'sha256:%064d\n' 3; else printf 'sha256:%064d\n' 1; fi
    else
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
    ps) printf '%s-id\n' "${@: -1}" ;;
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
        if [[ ${SLOW_MIGRATION:-0} == 1 ]]; then
            touch "$TEST_DIRECTORY/migrate-ready"
            exec /bin/sleep 30
        fi
        [[ ${FAIL_MIGRATION:-0} != 1 ]]
        ;;
    stop)
        [[ $* == '--timeout 45 app admin backup' ]] || exit 92
        echo stop-app >> "$TEST_LOG"
        ;;
    start)
        if [[ $* == backup ]]; then
            echo start-backup >> "$TEST_LOG"
        elif [[ $* == 'app admin backup' ]]; then
            echo start-existing >> "$TEST_LOG"
        else
            exit 93
        fi
        ;;
    up)
        if [[ ${*: -2} == 'app admin' ]]; then
            if [[ $rollback == true ]]; then
                echo rollback >> "$TEST_LOG"
                printf old > "$TEST_DIRECTORY/active"
            else
                echo up-app >> "$TEST_LOG"
                printf new > "$TEST_DIRECTORY/active"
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
    printf 'DOMAIN=review.invalid\n' > "$TEST_DIRECTORY/deploy/vps/.env"
    printf certificate > "$TEST_DIRECTORY/deploy/vps/secrets/data-protection.pfx"
    printf certificate > "$TEST_DIRECTORY/deploy/vps/secrets/admin-tls.pfx"
    printf 'patient=kept;appointments=kept;payments=kept\n' > "$TEST_DIRECTORY/data"
    cat > "$TEST_DIRECTORY/deploy/vps/backup.sh" <<'BACKUP'
#!/usr/bin/env bash
set -Eeuo pipefail
echo backup >> "$TEST_LOG"
[[ ${FAIL_BACKUP:-0} != 1 ]]
if [[ ${FAIL_FINAL_BACKUP:-0} == 1 ]] && grep -q '^stop-app$' "$TEST_LOG"; then exit 1; fi
if [[ ${SLOW_FINAL_BACKUP:-0} == 1 ]] && grep -q '^stop-app$' "$TEST_LOG"; then
    touch "$TEST_DIRECTORY/paused-ready"
    exec /bin/sleep 30
fi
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
run_case patch success
! grep -Eq '^(stop-app|migrate|permissions|rollback)$' "$TEST_LOG"
[[ $(grep -c '^backup$' "$TEST_LOG") == 1 ]]
grep -q '^up-app$' "$TEST_LOG"
[[ $(paste -sd, "$TEST_LOG") == config,build,check,backup,up-app,up-backup,prune-app,prune-admin,prune-backup ]]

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

run_signal_case() {
    local name=$1 ready_file=$2
    shift 2
    export TEST_DIRECTORY="/tmp/update-tests/$name"
    export TEST_LOG="$TEST_DIRECTORY/events"
    mkdir -p "$TEST_DIRECTORY/deploy/vps/secrets" "$TEST_DIRECTORY/deploy/vps/.local"
    cp /source/deploy/vps/atualizar.sh "$TEST_DIRECTORY/deploy/vps/"
    cp /source/deploy/vps/compose.yaml "$TEST_DIRECTORY/deploy/vps/"
    printf 'DOMAIN=review.invalid\n' > "$TEST_DIRECTORY/deploy/vps/.env"
    printf certificate > "$TEST_DIRECTORY/deploy/vps/secrets/data-protection.pfx"
    printf certificate > "$TEST_DIRECTORY/deploy/vps/secrets/admin-tls.pfx"
    cat > "$TEST_DIRECTORY/deploy/vps/backup.sh" <<'BACKUP'
#!/usr/bin/env bash
set -Eeuo pipefail
echo backup >> "$TEST_LOG"
if [[ ${SLOW_FINAL_BACKUP:-0} == 1 ]] && grep -q '^stop-app$' "$TEST_LOG"; then
    touch "$TEST_DIRECTORY/paused-ready"
    exec /bin/sleep 30
fi
BACKUP
    printf '#!/usr/bin/env bash\necho permissions >> "$TEST_LOG"\n' > "$TEST_DIRECTORY/deploy/vps/permissoes-runtime.sh"
    : > "$TEST_LOG"
    env DEPLOY_REVISION=0000000000000000000000000000000000000002 "$@" \
        bash "$TEST_DIRECTORY/deploy/vps/atualizar.sh" > "$TEST_DIRECTORY/output" 2>&1 &
    local pid=$!
    for _ in {1..100}; do [[ -f $TEST_DIRECTORY/$ready_file ]] && break; /bin/sleep 0.05; done
    [[ -f $TEST_DIRECTORY/$ready_file ]] || { kill -TERM "$pid" 2>/dev/null || true; echo "Timeout waiting for $name" >&2; exit 1; }
    kill -TERM "$pid"
    local status=0
    wait "$pid" || status=$?
    (( status != 0 )) || { echo "Expected non-zero status for $name" >&2; exit 1; }
}

run_signal_case sigterm-before-migration paused-ready SCHEMA_STATUS=2 SLOW_FINAL_BACKUP=1
grep -q '^stop-app$' "$TEST_LOG"
grep -q '^start-existing$' "$TEST_LOG"
! grep -q '^migrate$' "$TEST_LOG"
grep -q '^stage=resumed$' "$TEST_DIRECTORY"/deploy/vps/.local/updates/*.state
grep -q 'interrompida antes das migrations' "$TEST_DIRECTORY/output"

run_signal_case sigterm-during-migration migrate-ready SCHEMA_STATUS=2 SLOW_MIGRATION=1
grep -q '^migrate$' "$TEST_LOG"
! grep -Eq '^(start-existing|rollback|up-app)$' "$TEST_LOG"
grep -q '^stage=failed$' "$TEST_DIRECTORY"/deploy/vps/.local/updates/*.state

echo 'Atualizador: 19 cenários verificados; PostgreSQL/proxy/volumes nunca parados ou removidos.'
