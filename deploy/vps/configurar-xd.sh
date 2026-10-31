#!/usr/bin/env bash
set -Eeuo pipefail
umask 077

# Each company's XD connection lives in the Admin panel (I10); the Compose no longer reads XD_* from .env.
echo 'Em multiempresa a ligacao ao XD configura-se no painel Admin, em Integracoes. Nada foi alterado.' >&2
exit 1

directory=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
cd "$directory"

if [[ ${1:-} == "--help" || ${1:-} == "-h" ]]; then
    echo "Uso:"
    echo "  sudo bash deploy/vps/configurar-xd.sh [IP_OU_HOST] [PORTA] [UTILIZADOR] [PASSWORD] [BASE_DADOS]"
    echo "  sudo bash deploy/vps/configurar-xd.sh --desativar"
    echo ""
    echo "Exemplos:"
    echo "  sudo bash deploy/vps/configurar-xd.sh 203.0.113.10 3308 leitura_gabinete Segredo123! xd"
    echo "  sudo bash deploy/vps/configurar-xd.sh  # Modo interativo com perguntas guiadas"
    exit 0
fi

if [[ ! -f .env ]]; then
    echo "Ficheiro deploy/vps/.env nao encontrado. Execute instalar.sh primeiro." >&2
    exit 1
fi

set_env_var() {
    local key="$1"
    local value="$2"
    if grep -q "^${key}=" .env; then
        sed -i "s|^${key}=.*|${key}=${value}|" .env
    else
        echo "${key}=${value}" >> .env
    fi
}

remove_env_var() {
    local key="$1"
    if grep -q "^${key}=" .env; then
        sed -i "/^${key}=/d" .env
    fi
}

if [[ ${1:-} == "--desativar" ]]; then
    echo "A desativar integracao com o XD no .env..."
    remove_env_var "XD_HOST"
    remove_env_var "XD_PORT"
    remove_env_var "XD_USER"
    remove_env_var "XD_PASSWORD"
    remove_env_var "XD_DATABASE"
    remove_env_var "XD_CONNECTION_STRING"
    echo "A reiniciar a aplicacao..."
    docker compose --project-name gabineteflow-vps --env-file .env -f compose.yaml up -d --no-deps --no-build app
    echo "Integracao com o XD desativada com sucesso. A aplicacao opera 100% autonoma."
    exit 0
fi

host=${1:-}
port=${2:-}
user=${3:-}
password=${4:-}
database=${5:-}

if [[ -z "$host" ]]; then
    echo "=== Configuracao da Ligacao ao XD (MariaDB/MySQL) ==="
    read -r -p "IP ou Host da base de dados do XD (ex: 203.0.113.10 ou vps-xd.cliente.pt): " host
    read -r -p "Porta [omissao: 3308]: " port
    read -r -p "Utilizador de leitura [omissao: root]: " user
    read -r -s -p "Password do utilizador: " password
    echo ""
    read -r -p "Nome da base de dados [omissao: xd]: " database
fi

host=$(echo "$host" | tr -d '[:space:]')
port=${port:-3308}
port=$(echo "$port" | tr -d '[:space:]')
user=${user:-root}
user=$(echo "$user" | tr -d '[:space:]')
database=${database:-xd}
database=$(echo "$database" | tr -d '[:space:]')

if [[ -z "$host" ]]; then
    echo "Erro: O IP ou Host do XD e obrigatorio." >&2
    exit 1
fi

echo ""
echo "A testar conectividade de rede com $host:$port..."
if timeout 3 bash -c "</dev/tcp/$host/$port" 2>/dev/null; then
    echo "Porta $port em $host respondeu com sucesso!"
else
    echo "Aviso: Nao foi possivel alcancar a porta $port em $host neste momento."
    echo "  (Certifique-se de que a firewall do servidor remoto ou a VPN/tunel permitem ligacoes desta VPS)."
    echo "  A configuracao sera gravada mesmo assim."
fi

set_env_var "XD_HOST" "$host"
set_env_var "XD_PORT" "$port"
set_env_var "XD_USER" "$user"
set_env_var "XD_PASSWORD" "$password"
set_env_var "XD_DATABASE" "$database"
# Without a fixed id it derives from the connection string, so a new host or password would orphan patient links.
grep -q '^XD_CONNECTION_ID=.' .env || set_env_var "XD_CONNECTION_ID" "$(cat /proc/sys/kernel/random/uuid)"
chmod 600 .env

echo "A aplicar configuracao e a reiniciar o servico..."
docker compose --project-name gabineteflow-vps --env-file .env -f compose.yaml up -d --no-deps --no-build app

echo ""
echo "=== Ligacao ao XD atualizada com sucesso! ==="
echo "Servidor XD: $host:$port"
echo "Base de dados: $database"
echo "Utilizador: $user"
echo "O GabineteFlow esta agora pronto a ler clientes e artigos deste servidor XD."
