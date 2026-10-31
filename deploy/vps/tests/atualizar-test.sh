#!/usr/bin/env bash
# Exercised with a fake Docker CLI in an isolated container; never touches a live installation.
set -Eeuo pipefail
[[ ${GF_PUBLISH_TEST_CONTAINER:-} == 1 ]] || exit 1
mkdir -p /tmp/update-tests/bin
cat > /tmp/update-tests/bin/docker <<'DOCKER'
#!/usr/bin/env bash
set -Eeuo pipefail
if [[ $1 == inspect ]]; then
    if [[ $3 == '{{.Image}}' ]]; then
        printf 'sha256:%064d\n' 1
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
    [[ $(sha256sum "$TEST_DIRECTORY/data") == "$before" ]]
}
run_case patch success
! grep -Eq '^(stop-app|migrate|permissions|rollback)$' "$TEST_LOG"
[[ $(grep -c '^backup$' "$TEST_LOG") == 1 ]]
grep -q '^up-app$' "$TEST_LOG"
[[ $(paste -sd, "$TEST_LOG") == config,build,check,backup,up-app,up-backup ]]

run_case migration success SCHEMA_STATUS=2
[[ $(grep -c '^backup$' "$TEST_LOG") == 2 ]]
grep -q '^stop-app$' "$TEST_LOG"
grep -q '^migrate$' "$TEST_LOG"
grep -q '^permissions$' "$TEST_LOG"
[[ $(paste -sd, "$TEST_LOG") == config,build,check,backup,stop-app,backup,migrate,admin-migrate,permissions,up-app,up-backup ]]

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
echo 'Atualizador: 13 cenários verificados; PostgreSQL/proxy/volumes nunca parados ou removidos.'
