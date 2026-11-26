#!/usr/bin/env bash
set -Eeuo pipefail
umask 077
directory=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
if [[ ${1:-} == --plataforma ]]; then
    shift
    exec bash "$directory/gf-clientes" instalar-plataforma "$@"
fi
panel_credentials=$directory/secrets/painel-admin-inicial.txt
first_install=false
services_paused=false
migration_started=false
handled_failure=false
active_child=""
credentials_hint() {
    [[ -f $panel_credentials ]] || return 0
    printf 'Para consultar a conta inicial do painel Admin: sudo cat %s\n' "$panel_credentials" >&2
}
run_interruptible() {
    "$@" &
    active_child=$!
    local status=0
    wait "$active_child" || status=$?
    active_child=""
    return "$status"
}
restore_paused_services() {
    if [[ $services_paused == true && $migration_started == false && $first_install != true ]]; then
        echo 'A instalacao foi interrompida antes das migrations. A retomar os servicos parados.' >&2
        "${compose[@]}" start proxy app admin backup || true
        services_paused=false
    fi
}
on_err() {
    local result=$?
    local line=$1
    handled_failure=true
    trap - ERR EXIT INT TERM HUP
    set +e
    restore_paused_services
    printf 'A instalacao falhou na linha %s. Corrija o erro e execute novamente; os dados foram conservados.\n' "$line" >&2
    credentials_hint
    exit "$result"
}
on_signal() {
    local code=$1
    handled_failure=true
    trap - ERR EXIT INT TERM HUP
    set +e
    if [[ -n ${active_child:-} ]]; then
        kill -TERM "$active_child" 2>/dev/null || true
        wait "$active_child" 2>/dev/null || true
        active_child=""
    fi
    restore_paused_services
    echo 'A instalacao foi interrompida. Os dados foram conservados.' >&2
    credentials_hint
    exit "$code"
}
on_exit() {
    if [[ $handled_failure == false ]]; then
        set +e
        restore_paused_services
    fi
}
trap 'on_err "$LINENO"' ERR
trap on_exit EXIT
trap 'on_signal 130' INT
trap 'on_signal 143' TERM
trap 'on_signal 129' HUP

test_mode=false
check_dns=true
positional=()
for argument in "$@"; do
    case $argument in
        --help)
            echo 'Uso: sudo bash deploy/vps/instalar.sh [gabinete.exemplo.pt] [email@exemplo.pt]'
            echo 'Na primeira instalacao pede a password do painel Admin (Enter gera uma); sem terminal, use ADMIN_PASSWORD=... e ADMIN_USERNAME=...'
            echo 'Ubuntu/Debian, dominio ja apontado a esta VPS, portas 80 e 443 disponiveis.'
            echo '--sem-verificar-dns: para dominios atras de um proxy como a Cloudflare.'
            echo '--teste [gabineteflow.home.arpa]: VM de teste com certificado interno, sem DNS publico.'
            echo '--plataforma <email ACME> <destinatário age>: instala a infraestrutura partilhada.'
            exit 0
            ;;
        --teste) test_mode=true ;;
        --sem-verificar-dns) check_dns=false ;;
        -*) echo "Opcao desconhecida: $argument" >&2; exit 1 ;;
        *) positional+=("$argument") ;;
    esac
done
set -- ${positional[@]+"${positional[@]}"}
[[ $EUID == 0 ]] || { echo 'Execute este instalador com sudo.' >&2; exit 1; }
cd "$directory"
lock_directory=$directory
[[ ! -f .env ]] || lock_directory=$(dirname -- "$(readlink -f -- .env)")
exec 9>"$lock_directory/.install.lock"
flock -n 9 || { echo 'Ja existe uma instalacao em curso.' >&2; exit 1; }

. /etc/os-release
[[ $ID == ubuntu || $ID == debian ]] || { echo 'Este instalador suporta Ubuntu e Debian.' >&2; exit 1; }

# All questions first: the rest runs unattended, and a rejected check leaves no .env holding a wrong domain.
first_install=false
if [[ -f .env ]]; then
    domain=$(sed -n 's/^DOMAIN=//p' .env | head -n 1)
    if [[ -n ${1:-} && ${1,,} != "$domain" ]]; then
        echo 'A instalacao existente usa outro dominio. Conserve o .env ou altere-o explicitamente.' >&2
        exit 1
    fi
    installed_test=false
    if grep -q '^INSTALL_MODE=teste$' .env; then installed_test=true; fi
    if $test_mode && ! $installed_test; then
        echo 'Esta instalacao nao e de teste: nao use --teste.' >&2
        exit 1
    fi
    test_mode=$installed_test
else
    first_install=true
    domain=${1:-}
    email=${2:-}
    if $test_mode; then
        domain=${domain:-gabineteflow.home.arpa}
        email=${email:-teste@example.com}
    fi
    [[ -n $domain ]] || read -r -p 'Dominio (ex.: gabinete.exemplo.pt): ' domain
    [[ -n $email ]] || read -r -p 'Email para certificados HTTPS: ' email
    domain=${domain,,}
    [[ $domain =~ ^[a-z0-9]([a-z0-9.-]*[a-z0-9])?\.[a-z]{2,63}$ && $domain != *..* ]] || { echo 'Indique um dominio DNS, sem https:// nem caminhos.' >&2; exit 1; }
    [[ $email =~ ^[a-zA-Z0-9._%+-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,}$ ]] || { echo 'Email invalido.' >&2; exit 1; }
    internal_name=false
    if [[ $domain == *.home.arpa || $domain == *.internal || $domain == *.test ]]; then internal_name=true; fi
    if $test_mode && ! $internal_name; then
        echo 'O modo de teste so aceita nomes .home.arpa, .internal ou .test.' >&2
        exit 1
    fi
    if ! $test_mode && $internal_name; then
        echo 'Este nome nao recebe certificado publico. Para uma VM de teste, use --teste.' >&2
        exit 1
    fi
    # Initial Admin panel account: ADMIN_USERNAME/ADMIN_PASSWORD from the environment, else asked on a terminal, else generated.
    admin_username=${ADMIN_USERNAME:-admin}
    admin_password=${ADMIN_PASSWORD:-}
    if [[ -z $admin_password && -t 0 ]]; then
        read -r -s -p 'Password inicial do painel Admin (Enter para gerar uma): ' admin_password
        echo
        if [[ -n $admin_password ]]; then
            read -r -s -p 'Repita a password: ' confirmation
            echo
            [[ $confirmation == "$admin_password" ]] || { echo 'As passwords nao coincidem.' >&2; exit 1; }
        fi
    fi
    [[ $admin_username =~ ^[a-zA-Z0-9._@-]{3,64}$ ]] || { echo 'Utilizador do painel invalido (letras, numeros, . _ @ -).' >&2; exit 1; }
    # Validated before .env exists: a rerun keeps the file, so a rejected password could not be corrected later.
    if [[ -n $admin_password ]]; then
        digits=${admin_password//[^0-9]/}
        [[ ${#admin_password} -ge 15 && $admin_password =~ [A-Z] && ${#digits} -ge 3 ]] \
            || { echo 'A password do painel precisa de 15+ caracteres, com uma maiuscula e 3 numeros.' >&2; exit 1; }
        [[ $admin_password =~ ^[[:graph:]]+$ && $admin_password != *"'"* ]] || { echo 'A password do painel nao pode ter espacos nem plicas.' >&2; exit 1; }
    fi
fi

if ! command -v openssl >/dev/null || ! command -v curl >/dev/null || ! command -v cron >/dev/null \
    || ! command -v dig >/dev/null || ! command -v ss >/dev/null; then
    apt-get update
    apt-get install -y openssl curl cron bind9-dnsutils iproute2
fi

checks=("$domain")
if $test_mode; then checks+=(--teste); fi
if ! $check_dns; then checks+=(--sem-verificar-dns); fi
bash "$directory/verificar-requisitos.sh" "${checks[@]}" || exit 1

if ! command -v docker >/dev/null || ! docker compose version >/dev/null 2>&1; then
    # Install from Docker's official apt repository, never pipe a downloaded script into a shell.
    apt-get update
    apt-get install -y ca-certificates curl openssl cron
    install -m 0755 -d /etc/apt/keyrings
    curl -fsSL "https://download.docker.com/linux/$ID/gpg" -o /etc/apt/keyrings/docker.asc
    chmod a+r /etc/apt/keyrings/docker.asc
    cat > /etc/apt/sources.list.d/docker.sources <<EOF
Types: deb
URIs: https://download.docker.com/linux/$ID
Suites: $VERSION_CODENAME
Components: stable
Architectures: $(dpkg --print-architecture)
Signed-By: /etc/apt/keyrings/docker.asc
EOF
    apt-get update
    apt-get install -y docker-ce docker-ce-cli containerd.io docker-buildx-plugin docker-compose-plugin
fi
systemctl enable --now docker
systemctl enable --now cron

if [[ ! -f .env ]]; then
    cat > .env <<EOF
DOMAIN=$domain
ACME_EMAIL=$email
POSTGRES_PASSWORD=$(openssl rand -hex 32)
PLATFORM_ADMIN_USERNAME=$admin_username
DATA_PROTECTION_PASSWORD=$(openssl rand -hex 32)
ADMIN_TLS_PASSWORD=$(openssl rand -hex 32)
APP_DB_PASSWORD=$(openssl rand -hex 32)
ENTITLEMENTS_DB_PASSWORD=$(openssl rand -hex 32)
EOF
    if $test_mode; then
        printf "INSTALL_MODE=teste\nCADDY_TLS='tls internal'\n" >> .env
    fi
fi
chmod 600 .env
# An interrupted installation may predate some values: each is generated once and existing ones are kept.
grep -q '^PLATFORM_ADMIN_USERNAME=' .env || printf 'PLATFORM_ADMIN_USERNAME=admin\n' >> .env
for secret in ADMIN_TLS_PASSWORD APP_DB_PASSWORD ENTITLEMENTS_DB_PASSWORD Communications__RecipientHashKey; do
    grep -q "^$secret=" .env || printf '%s=%s\n' "$secret" "$(openssl rand -hex 32)" >> .env
done
set -a
. ./.env
set +a

mkdir -p secrets .local/backups
chmod 700 secrets .local .local/backups
# The .env, which goes into backups, only ever holds the hash. This file keeps the password findable after a failure.
if [[ -z ${PLATFORM_ADMIN_PASSWORD_HASH:-} && ! -f $panel_credentials ]]; then
    [[ -n ${admin_password:-} ]] || admin_password="Gf!$(openssl rand -hex 20)A9"
    printf 'Utilizador: %s\nPassword: %s\n' "$PLATFORM_ADMIN_USERNAME" "$admin_password" > "$panel_credentials"
fi
if [[ ! -f secrets/data-protection.pfx ]]; then
    temporary=$(mktemp -d "$directory/secrets/cert.XXXXXX")
    openssl req -x509 -newkey rsa:3072 -nodes -days 3650 -subj '/CN=GabineteFlow Data Protection' -keyout "$temporary/key.pem" -out "$temporary/cert.pem" 2>/dev/null
    export KEY_PASSWORD=$DATA_PROTECTION_PASSWORD
    openssl pkcs12 -export -out secrets/data-protection.pfx -inkey "$temporary/key.pem" -in "$temporary/cert.pem" -passout env:KEY_PASSWORD
    unset KEY_PASSWORD
    rm -f -- "$temporary/key.pem" "$temporary/cert.pem"
    rmdir -- "$temporary"
fi
chown 0:1654 secrets/data-protection.pfx
chmod 640 secrets/data-protection.pfx
# Separate from the Data Protection certificate: it can be renewed without touching the integration keys.
if [[ ! -f secrets/admin-tls.pfx || ! -f secrets/admin-tls.crt ]]; then
    temporary=$(mktemp -d "$directory/secrets/cert.XXXXXX")
    openssl req -x509 -newkey rsa:3072 -nodes -days 3650 -subj '/CN=GabineteFlow Admin' \
        -addext 'subjectAltName=DNS:localhost,IP:127.0.0.1,IP:::1' -addext 'extendedKeyUsage=serverAuth' \
        -keyout "$temporary/key.pem" -out "$temporary/cert.pem" 2>/dev/null
    export KEY_PASSWORD=$ADMIN_TLS_PASSWORD
    openssl pkcs12 -export -out secrets/admin-tls.pfx -inkey "$temporary/key.pem" -in "$temporary/cert.pem" -passout env:KEY_PASSWORD
    unset KEY_PASSWORD
    mv -- "$temporary/cert.pem" secrets/admin-tls.crt
    rm -f -- "$temporary/key.pem"
    rmdir -- "$temporary"
fi
chown 0:1654 secrets/admin-tls.pfx
chmod 640 secrets/admin-tls.pfx
chmod 644 secrets/admin-tls.crt

compose=(docker compose --project-name gabineteflow-vps --env-file "$directory/.env" -f "$directory/compose.yaml")
"${compose[@]}" config --quiet
"${compose[@]}" build app admin backup
"${compose[@]}" up -d --wait --wait-timeout 120 postgres
if [[ $first_install != true ]]; then
    run_interruptible bash "$directory/backup.sh"
fi
services_paused=true
run_interruptible "${compose[@]}" stop proxy app admin backup
migration_started=true
run_interruptible "${compose[@]}" run --rm --no-deps migrate
run_interruptible "${compose[@]}" run --rm --no-deps admin-migrate
run_interruptible bash "$directory/permissoes-runtime.sh"
if [[ -z ${PLATFORM_ADMIN_PASSWORD_HASH:-} ]]; then
    # Through stdin: neither the password nor the hash appear in a process list.
    panel_hash=$(sed -n 's/^Password: //p' "$panel_credentials" \
        | "${compose[@]}" run --rm -T --no-deps admin-migrate --hash-admin-password)
    [[ -n $panel_hash ]] || { echo 'Nao foi possivel gerar o hash da password do painel.' >&2; false; }
    printf "PLATFORM_ADMIN_PASSWORD_HASH='%s'\n" "$panel_hash" >> .env
fi
# Idempotent: an existing account and its current password are left unchanged.
run_interruptible "${compose[@]}" run --rm --no-deps admin-provision
run_interruptible "${compose[@]}" up -d --wait --wait-timeout 180 app admin proxy backup
services_paused=false

# Scheduled backups run in the backup service, configured in the Admin panel; remove the former cron entry.
rm -f /etc/cron.d/gabineteflow /usr/local/sbin/gabineteflow-backup

echo 'A aguardar HTTPS (ate 2 minutos)...'
# Test mode has an internal certificate and no public DNS: reach the local proxy directly.
curl_tls=()
if $test_mode; then curl_tls=(--insecure --resolve "$DOMAIN:443:127.0.0.1"); fi
ready=false
for attempt in {1..24}; do
    if curl --fail --silent --show-error --max-time 5 "${curl_tls[@]}" "https://$DOMAIN/health/live" >/dev/null 2>&1; then
        ready=true
        break
    fi
    sleep 5
done
if [[ $ready != true ]]; then
    echo 'Os contentores foram iniciados, mas HTTPS ainda nao respondeu. Verifique DNS, portas 80/443 e os logs do proxy:' >&2
    echo 'cd deploy/vps && sudo docker compose logs --tail 100 proxy app admin' >&2
    credentials_hint
    exit 1
fi
printf '\nGabineteFlow disponivel: https://%s\n' "$DOMAIN"
if $test_mode; then
    printf 'Modo de teste: certificado interno, o navegador vai mostrar um aviso.\n'
    printf 'No seu computador, acrescente ao ficheiro hosts: %s %s\n' "$(hostname -I | awk '{ print $1 }')" "$DOMAIN"
fi
if [[ $first_install == true ]]; then
    printf '\nPainel Admin, so por tunel SSH (ver deploy/vps/README.md):\n'
    cat "$panel_credentials"
else
    echo 'As contas e passwords existentes foram conservadas.'
    credentials_hint
fi
printf '\nA aplicacao ainda nao tem contas. No painel, crie a empresa do cliente: ficam criados a Sede e o lider, que entra em https://%s e cria a equipa.\n' "$DOMAIN"
if [[ -f $panel_credentials ]]; then
    printf 'Depois de mudar a password no painel, apague %s.\n' "$panel_credentials"
fi
echo 'Configuracao guardada em deploy/vps/.env (acesso root).'
echo 'Backup diario pelo servico backup (03:00 Europe/Lisbon por omissao): a primeira copia local e feita ao arrancar.'
echo 'Para copias cifradas fora da VPS, configure destinos SFTP e a chave age no painel Admin, em Backups.'
