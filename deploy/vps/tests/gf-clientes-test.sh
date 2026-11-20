#!/usr/bin/env bash
# Run on the host. Docker, PostgreSQL, Caddy, openssl and age are simulated.
set -Eeuo pipefail
source_directory=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)
fixture=$(mktemp -d)
trap 'rm -rf -- "$fixture"' EXIT
state=$fixture/state
log=$fixture/operations
failure=$fixture/failure
vps=$fixture/release/deploy/vps
mkdir -p "$fixture/bin" "$vps" "$state"
cp "$source_directory/"{*.sql,extrair-backup-cliente.py} "$vps/"
cp "$source_directory/gf-clientes" "$vps/gf-clientes"
# Only make the private workspace usable in non-root and non-Linux test runners.
sed -i -e 's/\[\[ \$EUID == 0 \]\]/true/' -e '/^    local active_swap$/,+3d' \
    -e "s@/dev/shm/gf-clientes@$fixture/gf-clientes@" "$vps/gf-clientes"
touch "$state/ready" "$log"
printf 'BACKUP_AGE_RECIPIENT=age1%058d\n' 1 > "$state/plataforma.env"
printf '%040d\n' 1 > "$fixture/release/.release-revision"

cat > "$fixture/bin/docker" <<'MOCK'
#!/usr/bin/env bash
set -eu
root=${0%/bin/*}
[[ $1 != image ]] || exit 0
[[ $1 == compose && $2 == --project-name ]]
project=$3
shift 3
while [[ $1 == --env-file || $1 == -f || $1 == --profile ]]; do shift 2; done
printf 'docker %s %s\n' "$project" "$*" >> "$root/operations"
case "$*" in
    *--hash-admin-password) read -r password; [[ ${#password} -ge 15 ]]; printf 'ExampleHash=\n' ;;
    *'run --rm -T --no-deps migrate')
        [[ $(cat "$root/failure" 2>/dev/null || :) != "migrate:$project:$DEPLOY_REVISION" ]] ;;
    'up -d --no-build --wait --wait-timeout 150 app')
        printf '%s\n' "$DEPLOY_REVISION" > "$GF_CLIENT_DIR/running" ;;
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
if [[ $1 == rand ]]; then printf '%0*d\n' "$(( $3 * 2 ))" "$RANDOM"; exit; fi
while (($#)); do
    case $1 in -out|-keyout) printf 'synthetic certificate\n' > "$2"; shift ;; esac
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
for configuration in "$root/state/clientes/"*/cliente.env; do
    if grep -Fxq "DOMAIN=$domain" "$configuration"; then
        revision=$(cat "${configuration%/*}/running")
        [[ $(cat "$root/failure" 2>/dev/null || :) != "health:$domain:$revision" ]]
        printf '{"status":"alive","revision":"%s"}\n' "$revision"
        exit
    fi
done
exit 1
MOCK
for command in chown; do
    printf '#!/usr/bin/env bash\nexit 0\n' > "$fixture/bin/$command"
done
if ! command -v flock >/dev/null; then
    printf '#!/usr/bin/env bash\nexit 0\n' > "$fixture/bin/flock"
fi
chmod +x "$fixture/bin/"*
export PATH="$fixture/bin:$PATH" GF_VPS_STATE=$state

run() { bash "$vps/gf-clientes" "$@" > "$fixture/stdout" 2> "$fixture/stderr"; }
must_fail() {
    if run "$@"; then printf 'Operação devia ter falhado: %s\n' "$*" >&2; return 1; fi
}
on_error() { cat "$fixture/stderr" "$log" >&2; }
trap on_error ERR

run novo alfa alfa.example.test
[[ -f $state/gf_alfa ]]
grep -Fq 'reverse_proxy app-alfa:8080' "$state/sites/alfa.caddy"
if grep -Fq -- "$(cat "$state/clientes/alfa/painel-admin-inicial.txt")" "$fixture/stdout" "$fixture/stderr"; then exit 1; fi
if grep -Eq ' up .* admin( |$)' "$log"; then exit 1; fi
must_fail novo alfa outro.example.test
must_fail novo duplicado ALFA.example.test
run novo beta beta.example.test
run novo gama gama.example.test
[[ $(sed -n 's/^ADMIN_LOCAL_PORT=//p' "$state/clientes/beta/cliente.env") == 7242 ]]
printf 'migrate:gf-cliente-falha:%040d\n' 1 > "$failure"
must_fail novo falha falha.example.test
[[ ! -e $state/gf_falha && ! -e $state/clientes/falha && -f $state/gf_alfa ]]
rm -- "$failure"
printf 'OK    novo isola domínios, bases, portas e credenciais\n'

run estado alfa --porta-admin
[[ $(cat "$fixture/stdout") == 7241 ]]
run admin-abrir alfa </dev/null
grep -Fxq 'Admin pronto' "$fixture/stdout"
grep -Fxq 'docker gf-cliente-alfa stop admin' "$log"
printf 'OK    Admin arranca a pedido e para ao fechar stdin\n'

run suspender beta
grep -q 'respond 503' "$state/sites/beta.caddy"
[[ -f $state/gf_beta && -f $state/clientes/beta/suspended ]]
run retomar beta
[[ ! -e $state/clientes/beta/suspended ]]
grep -q 'reverse_proxy app-beta' "$state/sites/beta.caddy"
printf 'OK    suspender e retomar conservam os dados\n'

revision_one=$(printf '%040d' 1)
revision_two=$(printf '%040d' 2)
printf '%s\n' "$revision_two" > "$fixture/release/.release-revision"
printf 'migrate:gf-cliente-beta:%s\n' "$revision_two" > "$failure"
: > "$log"
must_fail atualizar --todos
[[ $(cat "$state/clientes/alfa/revision") == "$revision_two" ]]
[[ $(cat "$state/clientes/beta/revision") == "$revision_one" ]]
[[ $(cat "$state/clientes/beta/running") == "$revision_one" ]]
[[ ! -e $state/clientes/beta/operation ]]
grep -Fq 'ALTER DATABASE "gf_beta_stage" RENAME TO "gf_beta"' "$log"
if grep -Fq 'gf-cliente-gama' "$log"; then exit 1; fi
printf 'health:beta.example.test:%s\n' "$revision_two" > "$failure"
must_fail atualizar beta
[[ $(cat "$state/clientes/beta/running") == "$revision_one" ]]
grep -Fxq 'Reversão aplicada a beta.' "$fixture/stderr"
printf 'OK    atualizar reverte falha de migração e saúde e interrompe o lote\n'

rm -- "$failure"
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
rm -- "$failure"
: > "$log"
run restaurar alfa --confirmar alfa < "$fixture/alfa.tar.gz"
[[ -f $state/clientes/alfa/delivery-off && -f $state/gf_beta ]]
grep -Fq 'ALTER DATABASE "gf_alfa_stage" RENAME TO "gf_alfa"' "$log"
if grep -Eq 'gf_beta|gf-cliente-beta|gf_gama|gf-cliente-gama' "$log"; then exit 1; fi
printf 'OK    restaurar rejeita cópia de outro cliente e verifica antes de trocar a base\n'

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
[[ ! -e $state/gf_alfa && ! -e $state/clientes/alfa && -f $state/gf_beta && -f $archive ]]
grep -Fxq 'docker gf-cliente-alfa down' "$log"
if grep -Eq 'down -v|DROP DATABASE IF EXISTS "gf_beta"|gf-cliente-beta down' "$log"; then exit 1; fi
printf 'OK    remover exige confirmação e cifra verificada sem apagar recursos alheios\n'
