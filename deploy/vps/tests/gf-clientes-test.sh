#!/usr/bin/env bash
# Simulated regressions for gf-clientes and extrair-backup-cliente.py.
# Docker, PostgreSQL, Caddy and age are simulated; openssl is verified both mocked and real (when installed).
set -Eeuo pipefail
source_directory=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)
if [[ -x /usr/bin/openssl ]]; then
    real_openssl=/usr/bin/openssl
else
    real_openssl=$(command -v openssl 2>/dev/null || :)
fi
fixture=$(mktemp -d)
trap 'rm -rf -- "$fixture"' EXIT
state=$fixture/state
log=$fixture/operations
chown_log=$fixture/chown.log
failure=$fixture/failure
vps=$fixture/release/deploy/vps
mkdir -p "$fixture/bin" "$fixture/nets" "$vps" "$state"
cp "$source_directory/"{*.sql,extrair-backup-cliente.py} "$vps/"
cp "$source_directory/gf-clientes" "$vps/gf-clientes"
# Only make the private workspace usable in non-root and non-Linux test runners.
sed -i -e 's/\[\[ \$EUID == 0 \]\]/true/' -e '/^    local active_swap$/,+3d' \
    -e "s@/dev/shm/gf-clientes@$fixture/gf-clientes@" "$vps/gf-clientes"
touch "$log" "$chown_log"
printf '%040d\n' 1 > "$fixture/release/.release-revision"

cat > "$fixture/bin/docker" <<'MOCK'
#!/usr/bin/env bash
set -eu
root=${0%/bin/*}
case ${1:-} in
    version)
        printf '28.1.0\n'
        exit 0 ;;
    image)
        if [[ $* == *pt.gabineteflow.sms-restore-block* ]]; then
            if [[ $(cat "$root/failure" 2>/dev/null || :) == unlabeled-image ]]; then echo '<no value>'; else echo 1; fi
        fi
        exit 0 ;;
    inspect)
        cid=${@: -1}
        [[ -f $root/nets/cid-$cid ]] && cat "$root/nets/cid-$cid"
        exit 0 ;;
    network)
        action=$2
        shift 2
        case $action in
            inspect)
                net=${@: -1}
                [[ -e $root/nets/$net ]] ;;
            create)
                net=${@: -1}
                printf 'docker network create %s\n' "$*" >> "$root/operations"
                touch "$root/nets/$net" ;;
            connect)
                cid=${@: -1}
                net=${@: -2:1}
                printf 'docker network connect %s\n' "$*" >> "$root/operations"
                printf '%s\n' "$net" >> "$root/nets/cid-$cid" ;;
            disconnect)
                cid=${@: -1}
                net=${@: -2:1}
                printf 'docker network disconnect %s\n' "$*" >> "$root/operations"
                if [[ -f $root/nets/cid-$cid ]]; then
                    grep -Fxv "$net" "$root/nets/cid-$cid" > "$root/nets/cid-$cid.tmp" || true
                    mv -f -- "$root/nets/cid-$cid.tmp" "$root/nets/cid-$cid"
                fi ;;
            rm)
                net=${@: -1}
                printf 'docker network rm %s\n' "$net" >> "$root/operations"
                if grep -Fxq "$net" "$root/nets/cid-"* 2>/dev/null; then
                    printf 'network %s has active endpoints\n' "$net" >&2
                    exit 1
                fi
                rm -f -- "$root/nets/$net" ;;
        esac
        exit 0 ;;
esac
[[ $1 == compose && $2 == --project-name ]]
project=$3
shift 3
while [[ $1 == --env-file || $1 == -f || $1 == --profile ]]; do shift 2; done
printf 'docker %s %s\n' "$project" "$*" >> "$root/operations"
case "$*" in
    'ps -q postgres') printf 'cid-postgres\n' ;;
    'ps -q proxy') printf 'cid-proxy\n' ;;
    *--hash-admin-password) read -r password; [[ ${#password} -ge 15 ]]; printf 'ExampleHash=\n' ;;
    *'migrate --quarantine-restored-sms --check-migrations')
        # compose.cliente.yaml does not pass GF_DELIVERY_OVERRIDE to migrate: only `run -e` reaches it.
        [[ $* == *' -e GF_DELIVERY_OVERRIDE=Off migrate '* ]]
        case $(cat "$root/failure" 2>/dev/null || :) in
            quarantine) exit 1 ;;
            old-quarantine-revision) printf 'Database schema is current.\n' ;;
            *) printf 'quarantine %s\n' "$project" >> "$root/operations"
               printf 'SMS restaurados em quarentena: 2\n' ;;
        esac ;;
    *'run --rm -T --no-deps migrate --check-migrations')
        target=${GF_MIGRATE_DB:-}
        printf 'check-migrations %s rev=%s db=%s\n' "$project" "$DEPLOY_REVISION" "$target" >> "$root/operations"
        fail_rule=$(cat "$root/failure" 2>/dev/null || :)
        if [[ $fail_rule == "check-migrations-3:$project:$DEPLOY_REVISION" || $fail_rule == "check-migrations-3:$project:$target" ]]; then
            exit 3
        fi
        if [[ $fail_rule == "check-migrations-1:$project" ]]; then
            exit 1
        fi ;;
    *'run --rm -T --no-deps migrate')
        fail_rule=$(cat "$root/failure" 2>/dev/null || :)
        [[ $fail_rule != "term-migrate:$project" ]] || kill -TERM "$PPID"
        [[ $fail_rule != "migrate:$project:$DEPLOY_REVISION" ]] ;;
    'up -d --no-build --wait --wait-timeout 150 app')
        mode=${GF_DELIVERY_OVERRIDE:-active}
        printf 'app-start %s rev=%s delivery=%s\n' "$project" "$DEPLOY_REVISION" "$mode" >> "$root/operations"
        printf '%s\n' "$DEPLOY_REVISION" > "$GF_CLIENT_DIR/running"
        printf '%s\n' "$mode" > "$GF_CLIENT_DIR/delivery_state" ;;
    'up -d --no-build admin')
        # admin-abrir blocks in `cat` after this; a signal rule makes the mock deliver
        # HUP/INT/TERM to gf-clientes while it waits, like a real terminal signal.
        fail_rule=$(cat "$root/failure" 2>/dev/null || :)
        case $fail_rule in
            hup-admin:*) kill -HUP "$PPID" ;;
            int-admin:*) kill -INT "$PPID" ;;
            term-admin:*) kill -TERM "$PPID" ;;
        esac ;;
    'exec -T postgres psql '*)
        input=
        database=
        while (($#)); do
            case $1 in -c) input="$input$2"; shift ;; -d) database=$2; shift ;; esac
            shift
        done
        if [[ -z $input ]]; then input=$(cat); fi
        # Keep credentials out of traces, even in synthetic tests.
        case $input in *'CREATE ROLE "'*) echo 'sql create roles' >> "$root/operations"; exit 0 ;; esac
        printf 'sql %s %s\n' "$database" "${input%%$'\n'*}" >> "$root/operations"
        case $input in
            'SELECT 1 FROM pg_database WHERE datname = '*)
                name=${input#*\'}
                name=${name%\'}
                if [[ -e $GF_VPS_STATE/$name ]]; then echo 1; fi ;;
            'CREATE DATABASE '*)
                name=${input#*\"}
                name=${name%%\"*}
                touch "$GF_VPS_STATE/$name" ;;
            'DROP DATABASE '*)
                name=${input#*\"}
                name=${name%%\"*}
                rm -f -- "$GF_VPS_STATE/$name" ;;
            'BEGIN; ALTER DATABASE '*)
                IFS='"' read -r _ name _ retired _ candidate _ final _ <<< "$input"
                [[ $name == "$final" && -e $GF_VPS_STATE/$candidate && ! -e $GF_VPS_STATE/$retired ]]
                mv -- "$GF_VPS_STATE/$name" "$GF_VPS_STATE/$retired"
                mv -- "$GF_VPS_STATE/$candidate" "$GF_VPS_STATE/$name" ;;
        esac ;;
    'exec -T postgres pg_dump '*) printf 'synthetic dump for %s\n' "${@: -1}" ;;
    'exec -T postgres pg_restore '*)
        grep -q '^synthetic dump' < /dev/stdin
        [[ $(cat "$root/failure" 2>/dev/null || :) != "restore:${@: -1}" ]] ;;
esac
MOCK
cat > "$fixture/bin/openssl" <<'MOCK'
#!/usr/bin/env bash
set -eu
root=${0%/bin/*}
if [[ $1 == rand ]]; then printf '%0*d\n' "$(( $3 * 2 ))" "$RANDOM"; exit; fi
if [[ $1 == x509 && $(cat "$root/failure" 2>/dev/null || :) == openssl-leaf ]]; then
    exit 1
fi
while (($#)); do
    case $1 in -out|-keyout) printf 'synthetic certificate %s\n' "$RANDOM" > "$2"; shift ;; esac
    shift
done
MOCK
cat > "$fixture/bin/age" <<'MOCK'
#!/usr/bin/env bash
set -eu
root=${0%/bin/*}
[[ $(cat "$root/failure" 2>/dev/null || :) != encryption ]]
printf 'age-encryption.org/v1\n'
cat
MOCK
cat > "$fixture/bin/curl" <<'MOCK'
#!/usr/bin/env bash
set -eu
root=${0%/bin/*}
url=${@: -1}
if [[ $url == https://localhost:* ]]; then exit 0; fi
domain=${url#https://}
domain=${domain%%/*}
for configuration in "${GF_VPS_STATE:-$root/state}/clientes/"*/cliente.env; do
    if grep -Fxq "DOMAIN=$domain" "$configuration"; then
        client_root=${configuration%/*}
        revision=$(cat "$client_root/running")
        delivery=$(cat "$client_root/delivery_state" 2>/dev/null || printf 'active')
        fail_rule=$(cat "$root/failure" 2>/dev/null || :)
        [[ $fail_rule != "health:$domain:$revision" ]]
        [[ $fail_rule != "health-active:$domain:$revision" || $delivery != active ]]
        [[ $fail_rule != "health-off:$domain:$revision" || $delivery != Off ]]
        printf '{"status":"alive","revision":"%s"}\n' "$revision"
        exit
    fi
done
exit 1
MOCK
cat > "$fixture/bin/chown" <<'MOCK'
#!/usr/bin/env bash
set -eu
root=${0%/bin/*}
printf 'chown %s\n' "$*" >> "$root/chown.log"
MOCK
has_real_flock=true
if ! command -v flock >/dev/null 2>&1; then
    has_real_flock=false
    cat > "$fixture/bin/flock" <<'MOCK'
#!/usr/bin/env bash
set -eu
root=${0%/bin/*}
if [[ ${2:-} == 8 && -f $root/fail-next-admin-lock ]]; then
    rm -f -- "$root/fail-next-admin-lock"
    exit 1
fi
exit 0
MOCK
fi
if ! command -v python3 >/dev/null 2>&1 && command -v python >/dev/null 2>&1; then
    printf '#!/usr/bin/env bash\nexec python "$@"\n' > "$fixture/bin/python3"
fi
chmod +x "$fixture/bin/"*
export PATH="$fixture/bin:$PATH" GF_VPS_STATE=$state

run() { bash "$vps/gf-clientes" "$@" > "$fixture/stdout" 2> "$fixture/stderr"; }
must_fail() {
    if run "$@"; then printf 'Operação devia ter falhado: %s\n' "$*" >&2; return 1; fi
}
on_error() { cat "$fixture/stderr" "$log" >&2; }
trap on_error ERR

# 0. Python archive extraction regressions (traversal, symlinks, hardlinks, duplicates, incomplete).
python3 -B -m unittest discover -s "$source_directory/tests" -p 'test_*.py' -v >/dev/null
printf 'OK    extrair-backup-cliente.py rejeita entradas maliciosas e arquivos incompletos\n'

# 1. Platform bootstrap creates CA (private key host-only, no shared ADMIN_TLS_PASSWORD in plataforma.env).
age_recipient=$(printf 'age1%058d' 1)
run instalar-plataforma infra@example.test "$age_recipient"
[[ -f $state/ready && -f $state/secrets/admin-ca.crt && -f $state/secrets/admin-ca.key ]]
if grep -Fq 'ADMIN_TLS_PASSWORD=' "$state/plataforma.env"; then exit 1; fi
printf 'OK    instalar-plataforma cria a CA Admin separada e prepara PostgreSQL/Caddy\n'

# 2. Client provisioning: isolation of domains, DBs, ports, per-client networks and per-client Admin TLS.
run novo alfa alfa.example.test
[[ -f $state/gf_alfa && -f $state/clientes/alfa/admin-tls.pfx ]]
grep -Fq 'reverse_proxy app-alfa:8080' "$state/sites/alfa.caddy"
grep -Fq 'docker network create --driver bridge --subnet 172.30.76.0/28 --gateway 172.30.76.1 --ip-range 172.30.76.8/29 gf-cliente-alfa' "$log"
grep -Fxq 'PROXY_IP=172.30.76.2' "$state/clientes/alfa/cliente.env"
if grep -Fq -- "$(cat "$state/clientes/alfa/painel-admin-inicial.txt")" "$fixture/stdout" "$fixture/stderr"; then exit 1; fi
if grep -Eq ' up .* admin( |$)' "$log"; then exit 1; fi
grep -Fq 'ALTER ROLE "gf_alfa_app" CONNECTION LIMIT 26' "$log" || exit 1
grep -Fq 'ALTER ROLE "gf_alfa_ent" CONNECTION LIMIT 6' "$log" || exit 1
grep -Fq 'ALTER ROLE "gf_alfa_owner" CONNECTION LIMIT 11' "$log" || exit 1
must_fail novo alfa outro.example.test
must_fail novo duplicado ALFA.example.test
run novo beta beta.example.test
run novo gama gama.example.test
[[ $(sed -n 's/^ADMIN_LOCAL_PORT=//p' "$state/clientes/beta/cliente.env") == 7242 ]]
[[ $(sed -n 's/^PROXY_IP=//p' "$state/clientes/beta/cliente.env") == 172.30.76.18 ]]
[[ $(sed -n 's/^ADMIN_TLS_PASSWORD=//p' "$state/clientes/alfa/cliente.env") != "$(sed -n 's/^ADMIN_TLS_PASSWORD=//p' "$state/clientes/beta/cliente.env")" ]]
printf 'migrate:gf-cliente-falha:%040d\n' 1 > "$failure"
must_fail novo falha falha.example.test
[[ ! -e $state/gf_falha && ! -e $state/clientes/falha && ! -e $fixture/nets/gf-cliente-falha && -f $state/gf_alfa ]]
# Early failure in novo BEFORE cliente.env exists must clean $client_dir and allow immediate retry.
printf 'openssl-leaf\n' > "$failure"
must_fail novo precoce precoce.example.test
[[ ! -e $state/clientes/precoce && ! -e $fixture/nets/gf-cliente-precoce ]]
rm -- "$failure"
run novo precoce precoce.example.test
[[ -f $state/clientes/precoce/cliente.env && -f $state/gf_precoce ]]
run remover precoce --confirmar precoce
[[ ! -e $state/clientes/precoce && ! -e $fixture/nets/gf-cliente-precoce ]]
printf 'OK    novo isola domínios, redes, bases, portas e credenciais e limpa falhas precoces\n'

# 3. Admin on demand + CA public certificate + env_value tolerance (CRLF, quotes, duplicate keys).
run estado alfa --porta-admin
[[ $(cat "$fixture/stdout") == 7241 ]]
run estado alfa --certificado-admin
cmp -s "$fixture/stdout" "$state/secrets/admin-ca.crt"
run admin-abrir alfa </dev/null
grep -Fxq 'Admin pronto' "$fixture/stdout"
grep -Fxq 'docker gf-cliente-alfa stop admin' "$log"
# Verify env_value handles quotes, CRLF and duplicate keys cleanly.
cp "$state/clientes/gama/cliente.env" "$fixture/gama.env.bak"
printf 'DOMAIN="gama.example.test"\r\n' >> "$state/clientes/gama/cliente.env"
run estado gama --porta-admin
[[ $(cat "$fixture/stdout") == 7243 ]]
mv -f "$fixture/gama.env.bak" "$state/clientes/gama/cliente.env"
printf 'OK    Admin arranca a pedido, serve o certificado CA e lê env com aspas/CRLF\n'

# 4. Suspend, resume and retomar --confirmar-envios reconciliation safety (phase=quiesce vs phase=verified).
run suspender beta
grep -q 'respond 503' "$state/sites/beta.caddy"
[[ -f $state/gf_beta && -f $state/clientes/beta/suspended ]]
run retomar beta
[[ ! -e $state/clientes/beta/suspended ]]
grep -q 'reverse_proxy app-beta' "$state/sites/beta.caddy"
# Put beta into suspended + delivery-off and fail health while delivery=Off -> rolls back safely in phase=quiesce.
run suspender beta
touch "$state/clientes/beta/delivery-off"
# Confirmation alone cannot reopen delivery, even with no surviving outbox evidence.
: > "$log"
for invalid in '--confirmar-envios --periodo-reconcilaod' '--periodo-reconciliado' '--confirmar-envios --periodo-reconciliado extra'; do
    must_fail retomar beta $invalid
    [[ -f $state/clientes/beta/delivery-off ]]
    [[ ! -s $log ]]
done
must_fail retomar beta --confirmar-envios
[[ -f $state/clientes/beta/delivery-off ]]
if grep -Fq 'delivery=active' "$log"; then exit 1; fi
printf 'unlabeled-image\n' > "$failure"
: > "$log"
must_fail retomar beta --confirmar-envios --periodo-reconciliado
grep -Fq 'não reconhece o bloqueio de planeamento' "$fixture/stderr"
[[ -f $state/clientes/beta/suspended && -f $state/clientes/beta/delivery-off && ! -e $state/clientes/beta/operation ]]
if grep -Eq 'app-start|^quarantine ' "$log"; then exit 1; fi
grep -Fq 'pt.gabineteflow.sms-restore-block: "1"' "$source_directory/compose.cliente.yaml"
for quarantine_failure in quarantine old-quarantine-revision; do
    printf '%s\n' "$quarantine_failure" > "$failure"
    : > "$log"
    must_fail retomar beta --confirmar-envios --periodo-reconciliado
    [[ -f $state/clientes/beta/suspended && -f $state/clientes/beta/delivery-off ]]
    if grep -Fq 'delivery=active' "$log"; then exit 1; fi
done
printf 'health-off:beta.example.test:%040d\n' 1 > "$failure"
: > "$log"
must_fail retomar beta --confirmar-envios --periodo-reconciliado
[[ -f $state/clientes/beta/suspended && -f $state/clientes/beta/delivery-off && ! -e $state/clientes/beta/operation ]]
grep -q 'respond 503' "$state/sites/beta.caddy"
if grep -Fq 'app-start gf-cliente-beta rev=0000000000000000000000000000000000000001 delivery=active' "$log"; then exit 1; fi
# Fail health AFTER delivery=active (phase=verified) -> must NOT rollback; preserves operation and delivery-off!
printf 'health-active:beta.example.test:%040d\n' 1 > "$failure"
: > "$log"
for invalid in '--confirmar-envios --periodo-reconcilaod' '--periodo-reconciliado' '--confirmar-envios --periodo-reconciliado extra'; do
    must_fail retomar beta $invalid
    [[ -f $state/clientes/beta/delivery-off ]]
    [[ ! -s $log ]]
done
must_fail retomar beta --confirmar-envios --periodo-reconciliado
[[ -f $state/clientes/beta/operation && -f $state/clientes/beta/delivery-off ]]
grep -q 'respond 503' "$state/sites/beta.caddy"
grep -Fq 'Revisão verificada; reabertura incompleta.' "$fixture/stderr"
# Manual operator reconciliation clears operation, then retomar --confirmar-envios succeeds.
rm -- "$failure" "$state/clientes/beta/operation"
: > "$log"
run retomar beta --confirmar-envios --periodo-reconciliado
[[ ! -e $state/clientes/beta/delivery-off && ! -e $state/clientes/beta/suspended && ! -e $state/clientes/beta/operation ]]
grep -q 'reverse_proxy app-beta' "$state/sites/beta.caddy"
awk '/^quarantine gf-cliente-beta$/ { quarantined = 1 }
     /app-start gf-cliente-beta.*delivery=active/ { active = 1; if (!quarantined) exit 1 }
     END { if (!active || !quarantined) exit 1 }' "$log"
grep -q '^GF_SMS_RESTORE_BLOCK_THROUGH=' "$state/clientes/beta/cliente.env"
# A malformed persisted limit refuses the resume before any service is touched.
cp -p "$state/clientes/beta/cliente.env" "$fixture/beta.env.limit-check"
touch "$state/clientes/beta/delivery-off"
printf '\nGF_SMS_RESTORE_BLOCK_THROUGH=07:00\n' >> "$state/clientes/beta/cliente.env"
: > "$log"
must_fail retomar beta --confirmar-envios --periodo-reconciliado
grep -Fq 'GF_SMS_RESTORE_BLOCK_THROUGH' "$fixture/stderr"
[[ -f $state/clientes/beta/delivery-off && ! -e $state/clientes/beta/operation ]]
if grep -Eq 'app-start|quarantine| stop ' "$log"; then exit 1; fi
mv -f -- "$fixture/beta.env.limit-check" "$state/clientes/beta/cliente.env"
rm -f -- "$state/clientes/beta/delivery-off"
printf 'OK    retomar --confirmar-envios valida em Off e protege reconciliação em phase=verified\n'

# 5. Update: --check-migrations downgrade block, rollback on migrate/health, phase=verified protection, batch stop.
revision_one=$(printf '%040d' 1)
revision_two=$(printf '%040d' 2)
printf '%s\n' "$revision_two" > "$fixture/release/.release-revision"
# Downgrade refusal via --check-migrations exit 3 must happen before stopping the service.
printf 'check-migrations-3:gf-cliente-beta:%s\n' "$revision_two" > "$failure"
: > "$log"
must_fail atualizar beta
[[ $(cat "$state/clientes/beta/revision") == "$revision_one" && ! -e $state/clientes/beta/operation ]]
if grep -q ' stop ' "$log"; then exit 1; fi
# Migration failure in batch stops batch and rolls back beta without touching gama.
# DB_POOL_* overrides in cliente.env size the CONNECTION LIMIT applied to each role.
printf 'DB_POOL_APP=6\n' >> "$state/clientes/beta/cliente.env"
printf 'migrate:gf-cliente-beta:%s\n' "$revision_two" > "$failure"
: > "$log"
must_fail atualizar --todos
grep -Fq 'ALTER ROLE "gf_alfa_app" CONNECTION LIMIT 26' "$log" || exit 1
grep -Fq 'ALTER ROLE "gf_beta_app" CONNECTION LIMIT 20' "$log" || exit 1
grep -Fq 'ALTER ROLE "gf_beta_ent" CONNECTION LIMIT 6' "$log" || exit 1
grep -Fq 'ALTER ROLE "gf_beta_owner" CONNECTION LIMIT 11' "$log" || exit 1
[[ $(cat "$state/clientes/alfa/revision") == "$revision_two" ]]
[[ $(cat "$state/clientes/beta/revision") == "$revision_one" ]]
[[ $(cat "$state/clientes/beta/running") == "$revision_one" ]]
[[ ! -e $state/clientes/beta/operation ]]
grep -Fq 'ALTER DATABASE "gf_beta_stage" RENAME TO "gf_beta"' "$log"
if grep -Fq 'gf-cliente-gama' "$log"; then exit 1; fi
# Health failure in maintenance (delivery=Off) rolls back cleanly.
printf 'health-off:beta.example.test:%s\n' "$revision_two" > "$failure"
must_fail atualizar beta
[[ $(cat "$state/clientes/beta/running") == "$revision_one" ]]
grep -Fxq 'Reversão aplicada a beta.' "$fixture/stderr"
# Health failure AFTER deliveries are re-enabled (phase=verified) must NOT rewind database!
printf 'health-active:beta.example.test:%s\n' "$revision_two" > "$failure"
: > "$log"
must_fail atualizar beta
[[ -f $state/clientes/beta/operation && $(cat "$state/clientes/beta/revision") == "$revision_two" ]]
grep -q 'respond 503' "$state/sites/beta.caddy"
grep -Fq 'Revisão verificada; reabertura incompleta.' "$fixture/stderr"
if grep -Fq 'ALTER DATABASE "gf_beta_stage" RENAME TO "gf_beta"' "$log"; then exit 1; fi
rm -- "$failure" "$state/clientes/beta/operation"
run retomar beta
# A signal during the per-client migration takes the same rollback as a failure.
printf '%040d\n' 3 > "$fixture/release/.release-revision"
printf 'term-migrate:gf-cliente-beta\n' > "$failure"
: > "$log"
must_fail atualizar beta
rm -- "$failure"
printf '%s\n' "$revision_two" > "$fixture/release/.release-revision"
grep -Fxq 'Reversão aplicada a beta.' "$fixture/stderr"
[[ $(cat "$state/clientes/beta/revision") == "$revision_two" && $(cat "$state/clientes/beta/running") == "$revision_two" ]]
[[ ! -e $state/clientes/beta/operation && -e $state/gf_beta && ! -e $state/gf_beta_previous ]]
grep -q 'reverse_proxy app-beta' "$state/sites/beta.caddy"
# HUP/INT/TERM keep the conventional 128+signo exit codes and still run the phase cleanup.
for signal_case in 'hup-admin 129' 'int-admin 130' 'term-admin 143'; do
    read -r signal_rule signal_expected <<< "$signal_case"
    printf '%s:gf-cliente-beta\n' "$signal_rule" > "$failure"
    : > "$log"
    signal_rc=0
    run admin-abrir beta || signal_rc=$?
    rm -- "$failure"
    [[ $signal_rc == "$signal_expected" ]] ||
        { printf 'sinal %s: saída %s, esperado %s\n' "$signal_rule" "$signal_rc" "$signal_expected" >&2; exit 1; }
    grep -Fxq 'docker gf-cliente-beta stop admin' "$log"
done
# A signal aimed only at the manager, after the Admin is ready and with the SSH stdin still open.
for signal_case in 'HUP 129' 'TERM 143'; do
    read -r signal_name signal_expected <<< "$signal_case"
    rm -f -- "$fixture/admin-stdin"
    mkfifo "$fixture/admin-stdin"
    exec 6<> "$fixture/admin-stdin"
    : > "$log"
    : > "$fixture/stdout"
    bash "$vps/gf-clientes" admin-abrir beta < "$fixture/admin-stdin" > "$fixture/stdout" 2> "$fixture/stderr" 6>&- &
    manager=$!
    for _ in {1..100}; do grep -Fxq 'Admin pronto' "$fixture/stdout" && break; sleep 0.1; done
    grep -Fxq 'Admin pronto' "$fixture/stdout"
    sleep 0.5
    kill -0 "$manager"
    kill -"$signal_name" "$manager"
    for _ in {1..50}; do kill -0 "$manager" 2>/dev/null || break; sleep 0.1; done
    if kill -0 "$manager" 2>/dev/null; then
        exec 6>&-
        printf 'admin-abrir ignorou %s depois de Admin pronto\n' "$signal_name" >&2
        exit 1
    fi
    signal_rc=0
    wait "$manager" || signal_rc=$?
    [[ $signal_rc == "$signal_expected" ]]
    grep -Fxq 'docker gf-cliente-beta stop admin' "$log"
    # The session reader is gone too: it held the client lock.
    if $has_real_flock; then flock -n "$state/clientes/beta/admin.lock" true; fi
    exec 6>&-
done
# SIGKILL skips every trap: the session reader must not keep admin.lock through fd 8.
rm -f -- "$fixture/admin-stdin"
mkfifo "$fixture/admin-stdin"
exec 6<> "$fixture/admin-stdin"
: > "$log"
bash "$vps/gf-clientes" admin-abrir beta < "$fixture/admin-stdin" > "$fixture/stdout" 2> "$fixture/stderr" 6>&- &
manager=$!
for _ in {1..100}; do grep -Fxq 'Admin pronto' "$fixture/stdout" && break; sleep 0.1; done
grep -Fxq 'Admin pronto' "$fixture/stdout"
kill -9 "$manager"
wait "$manager" 2>/dev/null || true
if $has_real_flock; then
    flock -n "$state/clientes/beta/admin.lock" true ||
        { printf 'admin.lock ficou preso pelo leitor de sessão\n' >&2; exit 1; }
fi
exec 6>&-
printf 'OK    atualizar bloqueia downgrade (--check-migrations), reverte pré-verificação e preserva phase=verified; sinais seguem o rollback e os códigos 129/130/143\n'

# 6. Restore: foreign copy rejected, --check-migrations downgrade block, rollback on migrate failure, ownership/perms.
printf 'chave-original\n' > "$state/clientes/alfa/keys/key-original.xml"
run backup alfa
archives=("$state/backups/alfa/"*.age)
archive=${archives[${#archives[@]}-1]}
tail -c +23 "$archive" > "$fixture/alfa.tar.gz"
: > "$log"
must_fail restaurar beta --confirmar beta < "$fixture/alfa.tar.gz"
[[ ! -s $log ]]
printf 'restore:gf_alfa_stage\n' > "$failure"
must_fail restaurar alfa --confirmar alfa < "$fixture/alfa.tar.gz"
if grep -q ' stop ' "$log"; then exit 1; fi
# Incoming copy from newer schema (--check-migrations exit 3 on stage) rejected before stopping service.
printf 'check-migrations-3:gf-cliente-alfa:gf_alfa_stage\n' > "$failure"
: > "$log"
must_fail restaurar alfa --confirmar alfa < "$fixture/alfa.tar.gz"
[[ ! -e $state/gf_alfa_stage && ! -e $state/clientes/alfa/operation ]]
if grep -q ' stop ' "$log"; then exit 1; fi
# Restore rollback when migrate fails after swap_databases and install_keys.
printf 'chave-depois\n' > "$state/clientes/alfa/keys/key-original.xml"
cp -p "$state/clientes/alfa/cliente.env" "$fixture/env-before-restore"
printf 'migrate:gf-cliente-alfa:%s\n' "$revision_two" > "$failure"
: > "$log"
must_fail restaurar alfa --confirmar alfa < "$fixture/alfa.tar.gz"
[[ ! -e $state/clientes/alfa/operation && ! -e $state/clientes/alfa/delivery-off ]]
[[ $(cat "$state/clientes/alfa/keys/key-original.xml") == chave-depois ]]
cmp "$fixture/env-before-restore" "$state/clientes/alfa/cliente.env"
grep -Fq 'ALTER DATABASE "gf_alfa_previous" RENAME TO "gf_alfa"' "$log"
grep -Fxq 'Reversão aplicada a alfa.' "$fixture/stderr"
# Quarantine failure restores the exact previous configuration, with or without a prior block.
for prior_block in absent present; do
    if [[ $prior_block == present ]]; then
        printf '\nGF_SMS_RESTORE_BLOCK_THROUGH=2026-01-01T00:00:00Z\n' >> "$state/clientes/alfa/cliente.env"
        touch "$state/clientes/alfa/delivery-off"
    fi
    cp -p "$state/clientes/alfa/cliente.env" "$fixture/env-before-restore"
    printf 'quarantine\n' > "$failure"
    must_fail restaurar alfa --confirmar alfa < "$fixture/alfa.tar.gz"
    cmp "$fixture/env-before-restore" "$state/clientes/alfa/cliente.env"
    [[ ! -e $state/clientes/alfa/operation ]]
    if [[ $prior_block == present ]]; then
        [[ -f $state/clientes/alfa/delivery-off ]]
    else
        [[ ! -e $state/clientes/alfa/delivery-off ]]
    fi
done
# Successful restore reapplies chown 0:1654 and chmod 640 on data-protection.pfx.
rm -- "$failure"
chmod 600 "$state/clientes/alfa/data-protection.pfx"
: > "$log"
: > "$chown_log"
run restaurar alfa --confirmar alfa < "$fixture/alfa.tar.gz"
grep -q '^quarantine gf-cliente-alfa$' "$log"
[[ -f $state/clientes/alfa/delivery-off && -f $state/gf_beta ]]
grep -Fq "chown 0:1654 $state/clientes/alfa/data-protection.pfx" "$chown_log"
if [[ $(uname -s) == Linux ]]; then
    [[ $(stat -c %a "$state/clientes/alfa/data-protection.pfx") == 640 ]]
fi
grep -Fq 'ALTER DATABASE "gf_alfa_stage" RENAME TO "gf_alfa"' "$log"
if grep -Eq 'gf_beta|gf-cliente-beta|gf_gama|gf-cliente-gama' "$log"; then exit 1; fi
printf 'OK    restaurar valida migrations, reverte falhas pós-troca e reaplica permissões do PFX\n'

# 7. backup --todos continues past a locked client and still backs up remaining clients.
rm -rf -- "$state/backups/beta" "$state/backups/gama"
if $has_real_flock; then
    exec 7>"$state/clientes/beta/admin.lock"
    flock -n 7
    must_fail backup --todos
    exec 7>&-
else
    touch "$fixture/fail-next-admin-lock"
    must_fail backup --todos
fi
gama_backups=("$state/backups/gama/"*.age)
[[ ${#gama_backups[@]} -ge 1 ]]
printf 'OK    backup --todos continua para os restantes clientes quando um está bloqueado\n'

# 8. Remove requires confirmation and verified encryption, cleans network without touching other clients.
: > "$log"
must_fail remover alfa --confirmar beta
[[ ! -s $log ]]
printf 'encryption\n' > "$failure"
must_fail remover alfa --confirmar alfa
[[ -f $state/gf_alfa && -f $archive ]]
if grep -Eq 'DROP DATABASE IF EXISTS "gf_alfa" |gf-cliente-alfa down' "$log"; then exit 1; fi
rm -- "$failure"
: > "$log"
run remover alfa --confirmar alfa
[[ ! -e $state/gf_alfa && ! -e $state/clientes/alfa && ! -e $fixture/nets/gf-cliente-alfa && -f $state/gf_beta && -f $fixture/nets/gf-cliente-beta && -f $archive ]]
grep -Fxq 'docker gf-cliente-alfa down' "$log"
grep -Fxq 'docker network rm gf-cliente-alfa' "$log"
if grep -Eq 'down -v|DROP DATABASE IF EXISTS "gf_beta"|gf-cliente-beta down|network rm gf-cliente-beta' "$log"; then exit 1; fi
printf 'OK    remover exige confirmação, cifra verificada e limpa a rede sem afetar outros clientes\n'

# 9. redes: reattaches every client network to postgres and proxy, idempotently, after the
# shared containers lost their attachments (as happens when compose recreates them).
: > "$fixture/nets/cid-cid-postgres"
: > "$fixture/nets/cid-cid-proxy"
: > "$log"
run redes
grep -Fq 'docker network connect --alias gf-postgres gf-cliente-beta cid-postgres' "$log" || exit 1
grep -Fq 'docker network connect --ip 172.30.76.18 gf-cliente-beta cid-proxy' "$log" || exit 1
grep -Fq 'docker network connect --alias gf-postgres gf-cliente-gama cid-postgres' "$log" || exit 1
grep -Fq 'docker network connect --ip 172.30.76.34 gf-cliente-gama cid-proxy' "$log" || exit 1
connects=$(grep -c '^docker network connect' "$log")
run redes
[[ $(grep -c '^docker network connect' "$log") == "$connects" ]]
printf 'OK    redes religa as redes de cliente ao PostgreSQL e ao Caddy de forma idempotente\n'

# 10. Real OpenSSL verification of CA:TRUE/pathlen:0/nameConstraints and per-client leaf CA:FALSE/serverAuth.
if [[ -n $real_openssl ]]; then
    printf '#!/usr/bin/env bash\nexec "%s" "$@"\n' "$real_openssl" > "$fixture/bin/openssl"
    chmod +x "$fixture/bin/openssl"
    real_state=$fixture/real-ssl-state
    mkdir -p "$real_state"
    GF_VPS_STATE=$real_state bash "$vps/gf-clientes" instalar-plataforma infra@example.test "$age_recipient" > "$fixture/stdout" 2> "$fixture/stderr"
    GF_VPS_STATE=$real_state bash "$vps/gf-clientes" novo realcli realcli.example.test > "$fixture/stdout" 2> "$fixture/stderr"
    ca_ext=$("$real_openssl" x509 -in "$real_state/secrets/admin-ca.crt" -noout -ext basicConstraints,keyUsage,nameConstraints)
    grep -Fq 'CA:TRUE, pathlen:0' <<< "$ca_ext"
    grep -Fq 'DNS:localhost' <<< "$ca_ext"
    grep -Fq 'IP:127.0.0.1/255.255.255.255' <<< "$ca_ext"
    leaf_pw=$(sed -n 's/^ADMIN_TLS_PASSWORD=//p' "$real_state/clientes/realcli/cliente.env")
    GF_CERT_PASSWORD=$leaf_pw "$real_openssl" pkcs12 -in "$real_state/clientes/realcli/admin-tls.pfx" \
        -passin env:GF_CERT_PASSWORD -clcerts -nokeys -out "$fixture/real-leaf.crt" 2>/dev/null
    "$real_openssl" verify -CAfile "$real_state/secrets/admin-ca.crt" "$fixture/real-leaf.crt" >/dev/null
    leaf_ext=$("$real_openssl" x509 -in "$fixture/real-leaf.crt" -noout -ext basicConstraints,keyUsage,extendedKeyUsage,subjectAltName)
    grep -Fq 'CA:FALSE' <<< "$leaf_ext"
    grep -Fq 'Digital Signature, Key Encipherment' <<< "$leaf_ext"
    grep -Fq 'TLS Web Server Authentication' <<< "$leaf_ext"
    grep -Fq 'DNS:localhost' <<< "$leaf_ext"
    printf 'OK    OpenSSL real confirma CA (pathlen:0, nameConstraints) e certificado leaf por cliente (CA:FALSE)\n'
fi
