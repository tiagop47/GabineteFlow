#!/usr/bin/env bash
# Read-only checks that run before the installer changes anything. Reports every problem at once.
# Usage: verificar-requisitos.sh <domain> [--teste] [--sem-verificar-dns]
set -Euo pipefail

domain=${1:?Indique o dominio}
shift
test_mode=false
check_dns=true
for argument in "$@"; do
    case $argument in
        --teste) test_mode=true ;;
        --sem-verificar-dns) check_dns=false ;;
        *) echo "Opcao desconhecida: $argument" >&2; exit 2 ;;
    esac
done
directory=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
meminfo=${GF_MEMINFO:-/proc/meminfo}
systemd_dir=${GF_SYSTEMD_DIR:-/run/systemd/system}

problems=()
warnings=()
problem() { problems+=("$1"); }
warning() { warnings+=("$1"); }

[[ -d $systemd_dir ]] || problem 'Este servidor nao usa systemd, necessario para manter o Docker ativo.'

memory_kb=$(awk '/^(MemTotal|SwapTotal):/ { total += $2 } END { print total + 0 }' "$meminfo")
memory_mb=$((memory_kb / 1024))
if (( memory_mb < 2048 )); then
    problem "Memoria insuficiente: ${memory_mb} MB com swap. A compilacao precisa de pelo menos 2 GB."
elif (( memory_mb < 3800 )); then
    warning "Memoria abaixo do recomendado: ${memory_mb} MB com swap (recomendado: 4 GB). A compilacao pode falhar."
fi

disk_gb=$(($(df -Pk -- "$directory" | awk 'NR == 2 { print $4 }') / 1024 / 1024))
if (( disk_gb < 10 )); then
    problem "Disco insuficiente: ${disk_gb} GB livres. Sao precisos pelo menos 10 GB."
elif (( disk_gb < 20 )); then
    warning "Disco abaixo do recomendado: ${disk_gb} GB livres (recomendado: 20 GB, mais os backups)."
fi

# On a rerun our own proxy holds these ports.
own_proxy=
if command -v docker >/dev/null; then
    own_proxy=$(docker ps -q --filter label=com.docker.compose.project=gabineteflow-vps \
        --filter label=com.docker.compose.service=proxy 2>/dev/null || true)
fi
if [[ -z $own_proxy ]]; then
    if command -v ss >/dev/null; then
        for port in 80 443; do
            if ss -ltnH | awk '{ print $4 }' | grep -Eq ":$port\$"; then
                problem "A porta $port ja esta ocupada por outro servico. Pare-o (por exemplo, Apache ou Nginx) e repita."
            fi
        done
    else
        warning 'Nao foi possivel verificar as portas 80 e 443 (comando ss em falta).'
    fi
fi

# Only called when a record does not match this machine's interfaces; sends nothing but the request itself.
public_address() { curl "-$1" --fail --silent --max-time 5 https://api.ipify.org 2>/dev/null || true; }

# family record_type -> checks that every record of that type points at this server.
check_records() {
    local family=$1 type=$2 records addresses public record wrong=()
    records=$(dig +short +time=3 +tries=2 "$type" "$domain" 2>/dev/null | grep -E "$([[ $family == 4 ]] && echo '^[0-9.]+$' || echo '^[0-9a-fA-F:]+$')" || true)
    [[ -n $records ]] || return 1
    addresses=$(ip "-$family" -o addr show scope global 2>/dev/null | awk '{ print $4 }' | cut -d/ -f1 || true)
    for record in $records; do
        grep -qxF -- "$record" <<<"$addresses" || wrong+=("$record")
    done
    (( ${#wrong[@]} > 0 )) || return 0
    public=$(public_address "$family")
    if [[ -z $public ]]; then
        if [[ $family == 4 ]]; then
            warning "Nao foi possivel confirmar que $domain aponta para este servidor ($type: ${wrong[*]})."
        else
            problem "$domain tem registo AAAA (${wrong[*]}), mas este servidor nao tem IPv6 acessivel. Apague o registo ou configure o IPv6."
        fi
        return 0
    fi
    for record in "${wrong[@]}"; do
        [[ $record == "$public" ]] || problem "$domain aponta para $record (registo $type), mas este servidor e $public. Corrija o DNS e repita."
    done
    return 0
}

if ! $test_mode && $check_dns; then
    if command -v dig >/dev/null; then
        has_a=true
        has_aaaa=true
        check_records 4 A || has_a=false
        check_records 6 AAAA || has_aaaa=false
        if ! $has_a && ! $has_aaaa; then
            problem "$domain ainda nao tem registo DNS. Crie um registo A para este servidor, aguarde a propagacao e repita."
        fi
    else
        warning 'Nao foi possivel verificar o DNS (comando dig em falta).'
    fi
fi

for message in ${warnings[@]+"${warnings[@]}"}; do
    printf 'Aviso: %s\n' "$message" >&2
done
if (( ${#problems[@]} > 0 )); then
    echo 'A instalacao nao comecou. Nada foi alterado no servidor. Corrija:' >&2
    for message in "${problems[@]}"; do
        printf -- '- %s\n' "$message" >&2
    done
    if ! $test_mode && $check_dns; then
        echo 'Se o dominio passa por um proxy como a Cloudflare, use --sem-verificar-dns.' >&2
    fi
    exit 1
fi
echo 'Requisitos verificados.'
