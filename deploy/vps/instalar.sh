#!/usr/bin/env bash
set -Eeuo pipefail
umask 077
trap 'printf "A instalacao falhou na linha %s. Corrija o erro e execute novamente; os dados foram conservados.\n" "$LINENO" >&2' ERR

if [[ ${1:-} == --help ]]; then
    echo 'Uso: sudo bash deploy/vps/instalar.sh [gabinete.exemplo.pt] [email@exemplo.pt]'
    echo 'Na primeira instalacao pede a password do admin (Enter gera uma); sem terminal, use ADMIN_PASSWORD=... e ADMIN_USERNAME=...'
    echo 'Ubuntu/Debian, dominio apontado a esta VPS, portas 80 e 443 disponiveis.'
    exit 0
fi
[[ $EUID == 0 ]] || { echo 'Execute este instalador com sudo.' >&2; exit 1; }
directory=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
cd "$directory"
lock_directory=$directory
[[ ! -f .env ]] || lock_directory=$(dirname -- "$(readlink -f -- .env)")
exec 9>"$lock_directory/.install.lock"
flock -n 9 || { echo 'Ja existe uma instalacao em curso.' >&2; exit 1; }

if ! command -v docker >/dev/null || ! docker compose version >/dev/null 2>&1; then
    # Install from Docker's official apt repository, never pipe a downloaded script into a shell.
    . /etc/os-release
    [[ $ID == ubuntu || $ID == debian ]] || { echo 'Este instalador suporta Ubuntu e Debian.' >&2; exit 1; }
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
if ! command -v openssl >/dev/null || ! command -v curl >/dev/null || ! command -v cron >/dev/null; then
    apt-get update
    apt-get install -y openssl curl cron
fi
systemctl enable --now docker
systemctl enable --now cron

first_install=false
if [[ ! -f .env ]]; then
    domain=${1:-}
    email=${2:-}
    [[ -n $domain ]] || read -r -p 'Dominio (ex.: gabinete.exemplo.pt): ' domain
    [[ -n $email ]] || read -r -p 'Email para certificados HTTPS: ' email
    domain=${domain,,}
    [[ $domain =~ ^[a-z0-9]([a-z0-9.-]*[a-z0-9])?\.[a-z]{2,63}$ && $domain != *..* ]] || { echo 'Indique um dominio DNS, sem https:// nem caminhos.' >&2; exit 1; }
    [[ $email =~ ^[a-zA-Z0-9._%+-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,}$ ]] || { echo 'Email invalido.' >&2; exit 1; }
    # Initial admin: ADMIN_USERNAME/ADMIN_PASSWORD from the environment, else asked on a terminal, else generated.
    admin_username=${ADMIN_USERNAME:-admin}
    admin_password=${ADMIN_PASSWORD:-}
    if [[ -z $admin_password && -t 0 ]]; then
        read -r -s -p 'Password do admin inicial (Enter para gerar uma): ' admin_password
        echo
        if [[ -n $admin_password ]]; then
            read -r -s -p 'Repita a password: ' confirmation
            echo
            [[ $confirmation == "$admin_password" ]] || { echo 'As passwords nao coincidem.' >&2; exit 1; }
        fi
    fi
    [[ -n $admin_password ]] || admin_password="Gf!$(openssl rand -hex 20)A9"
    [[ $admin_username =~ ^[a-zA-Z0-9._@-]{3,64}$ ]] || { echo 'Utilizador admin invalido (letras, numeros, . _ @ -).' >&2; exit 1; }
    # Validated before .env exists: a rerun keeps the file, so a rejected password could not be corrected later.
    digits=${admin_password//[^0-9]/}
    [[ ${#admin_password} -ge 5 && $admin_password =~ [A-Z] && ${#digits} -ge 3 ]] \
        || { echo 'A password do admin precisa de 5+ caracteres, com uma maiuscula e 3 numeros.' >&2; exit 1; }
    [[ $admin_password =~ ^[[:graph:]]+$ && $admin_password != *"'"* ]] || { echo 'A password do admin nao pode ter espacos nem plicas.' >&2; exit 1; }
    cat > .env <<EOF
DOMAIN=$domain
ACME_EMAIL=$email
CLINIC_ID=$(cat /proc/sys/kernel/random/uuid)
CLINIC_NAME=Gabinete
POSTGRES_PASSWORD=$(openssl rand -hex 32)
ADMIN_USERNAME=$admin_username
ADMIN_PASSWORD='$admin_password'
DATA_PROTECTION_PASSWORD=$(openssl rand -hex 32)
APP_DB_PASSWORD=$(openssl rand -hex 32)
EOF
    first_install=true
fi
chmod 600 .env
# Installations created before the runtime role existed get its password once; existing values are kept.
grep -q '^APP_DB_PASSWORD=' .env || printf 'APP_DB_PASSWORD=%s\n' "$(openssl rand -hex 32)" >> .env
grep -q '^Communications__RecipientHashKey=' .env || printf 'Communications__RecipientHashKey=%s\n' "$(openssl rand -hex 32)" >> .env
set -a
. ./.env
set +a
if [[ -n ${1:-} && ${1,,} != "$DOMAIN" ]]; then
    echo 'A instalacao existente usa outro dominio. Conserve o .env ou altere-o explicitamente.' >&2
    exit 1
fi

mkdir -p secrets .local/backups
chmod 700 secrets .local .local/backups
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

compose=(docker compose --project-name gabineteflow-vps --env-file "$directory/.env" -f "$directory/compose.yaml")
"${compose[@]}" config --quiet
"${compose[@]}" build app backup
"${compose[@]}" up -d --wait --wait-timeout 120 postgres
if [[ $first_install != true ]]; then
    bash "$directory/backup.sh"
fi
"${compose[@]}" stop proxy app backup
"${compose[@]}" run --rm --no-deps --no-build migrate
bash "$directory/permissoes-runtime.sh"
"${compose[@]}" run --rm --no-deps --no-build initialize
"${compose[@]}" up -d app proxy backup

# Scheduled backups run in the backup service, configured in the Admin panel; remove the former cron entry.
rm -f /etc/cron.d/gabineteflow /usr/local/sbin/gabineteflow-backup

echo 'A aguardar HTTPS publico (ate 2 minutos)...'
ready=false
for attempt in {1..24}; do
    if curl --fail --silent --show-error --max-time 5 "https://$DOMAIN/health/live" >/dev/null 2>&1; then
        ready=true
        break
    fi
    sleep 5
done
if [[ $ready != true ]]; then
    echo 'Os contentores foram iniciados, mas HTTPS ainda nao respondeu. Verifique DNS, portas 80/443 e os logs do proxy:' >&2
    echo 'cd deploy/vps && sudo docker compose logs --tail 100 proxy app' >&2
    exit 1
fi
printf '\nGabineteFlow disponivel: https://%s\n' "$DOMAIN"
if [[ $first_install == true ]]; then
    printf 'Utilizador inicial: %s\nPassword inicial: %s\n' "$ADMIN_USERNAME" "$ADMIN_PASSWORD"
else
    echo 'As contas e passwords existentes foram conservadas.'
fi
echo 'Credenciais de instalacao guardadas em deploy/vps/.env (acesso root).'
echo 'Backup diario pelo servico backup (03:00 Europe/Lisbon por omissao): a primeira copia local e feita ao arrancar.'
echo 'Para copias cifradas fora da VPS, configure destinos SFTP e a chave age no painel Admin, em Backups.'
