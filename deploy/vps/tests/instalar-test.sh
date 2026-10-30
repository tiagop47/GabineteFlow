#!/usr/bin/env bash
# Run only inside a disposable container with the repository mounted at /source:ro.
# Every external effect is mocked: nothing is installed, no container starts and no DNS is queried.
set -Euo pipefail
[[ ${GF_PUBLISH_TEST_CONTAINER:-} == 1 && ! -e /opt/gabineteflow ]] || {
    echo 'Este teste exige um contentor descartável sem instalação existente.' >&2
    exit 1
}
failures=0
check() { # label condition...
    local label=$1
    shift
    if "$@"; then printf 'OK    %s\n' "$label"; else printf 'FALHA %s\n' "$label"; failures=$((failures + 1)); fi
}
contains() { grep -Fq -- "$2" <<<"$1"; }
lacks() { ! grep -Fq -- "$2" <<<"$1"; }
absent() { [[ ! -e $1 ]]; }
present() { [[ -e $1 ]]; }

mock=/tmp/mock-bin
mkdir -p "$mock" /tmp/fake-systemd
mock_command() { printf '#!/usr/bin/env bash\n%s\n' "$2" > "$mock/$1"; chmod +x "$mock/$1"; }
mock_command apt-get 'echo "$*" >> /tmp/apt.log'
mock_command systemctl 'exit 0'
mock_command cron 'exit 0'
mock_command docker 'if [[ ${1:-} == ps ]]; then cat /tmp/docker-ps 2>/dev/null; fi; exit 0'
mock_command dig 'case " $* " in *" A "*) cat /tmp/dig-a 2>/dev/null ;; *" AAAA "*) cat /tmp/dig-aaaa 2>/dev/null ;; esac; exit 0'
mock_command ip 'case " $* " in *" -4 "*) echo "2: eth0    inet 203.0.113.10/24 brd 203.0.113.255 scope global eth0" ;; esac; exit 0'
mock_command ss 'cat /tmp/ss-output 2>/dev/null; exit 0'
mock_command df 'printf "Filesystem 1K-blocks Used Available Use%% Mounted\nfake 99999999 0 %s 0%% /\n" "${MOCK_DISK_KB:-52428800}"'
mock_command curl 'if [[ $* == *api.ipify.org* ]]; then [[ -f /tmp/public-ip ]] && cat /tmp/public-ip || exit 7; exit 0; fi; echo "$*" >> /tmp/curl.log; exit "${MOCK_HTTPS_EXIT:-0}"'
mock_command hostname 'echo 192.0.2.50'
printf 'MemTotal: 4194304 kB\nSwapTotal: 0 kB\n' > /tmp/meminfo
export PATH="$mock:$PATH" GF_MEMINFO=/tmp/meminfo GF_SYSTEMD_DIR=/tmp/fake-systemd

reset() {
    rm -rf /tmp/vps /tmp/apt.log /tmp/curl.log /tmp/dig-a /tmp/dig-aaaa /tmp/ss-output /tmp/public-ip /tmp/docker-ps
    mkdir -p /tmp/vps
    cp -r /source/deploy/vps/. /tmp/vps/
    rm -rf /tmp/vps/.env /tmp/vps/secrets /tmp/vps/.local
    echo 203.0.113.10 > /tmp/dig-a
}
install() { output=$(ADMIN_PASSWORD=Admin123 bash /tmp/vps/instalar.sh "$@" </dev/null 2>&1); status=$?; }
verify() { output=$(bash /tmp/vps/verificar-requisitos.sh "$@" 2>&1); status=$?; }

reset
verify gabinete.example
check 'requisitos corretos passam' test "$status" = 0
contains_ok=$output
check 'requisitos corretos sem avisos' lacks "$contains_ok" 'Aviso'

rm /tmp/dig-a
verify gabinete.example
check 'sem registo DNS recusa' test "$status" = 1
check 'sem registo DNS explica' contains "$output" 'ainda nao tem registo DNS'

echo 198.51.100.7 > /tmp/dig-a
echo 203.0.113.99 > /tmp/public-ip
verify gabinete.example
check 'DNS para outro servidor recusa' test "$status" = 1
check 'DNS errado mostra os dois enderecos' contains "$output" '198.51.100.7'
check 'DNS errado sugere a Cloudflare' contains "$output" '--sem-verificar-dns'

echo 198.51.100.7 > /tmp/public-ip
verify gabinete.example
check 'IP publico atras de NAT aceite' test "$status" = 0

rm /tmp/public-ip
verify gabinete.example
check 'IP publico desconhecido so avisa' test "$status" = 0
check 'IP publico desconhecido avisa' contains "$output" 'Nao foi possivel confirmar'

echo 2001:db8::1 > /tmp/dig-aaaa
verify gabinete.example
check 'AAAA sem IPv6 recusa' test "$status" = 1
rm /tmp/dig-aaaa

echo 198.51.100.7 > /tmp/dig-a
echo 203.0.113.99 > /tmp/public-ip
verify gabinete.example --sem-verificar-dns
check 'sem verificar DNS ignora o registo' test "$status" = 0
verify gabinete.home.arpa --teste
check 'modo de teste ignora o DNS' test "$status" = 0
echo 203.0.113.10 > /tmp/dig-a

echo 'LISTEN 0 511 0.0.0.0:80 0.0.0.0:*' > /tmp/ss-output
verify gabinete.example
check 'porta ocupada recusa' test "$status" = 1
check 'porta ocupada indica qual' contains "$output" 'A porta 80'
echo 'LISTEN 0 511 0.0.0.0:8080 0.0.0.0:*' > /tmp/ss-output
verify gabinete.example
check 'porta 8080 nao se confunde com a 80' test "$status" = 0
echo 'LISTEN 0 511 0.0.0.0:443 0.0.0.0:*' > /tmp/ss-output
echo abc123 > /tmp/docker-ps
verify gabinete.example
check 'o proprio proxy nao conta como porta ocupada' test "$status" = 0
rm /tmp/ss-output /tmp/docker-ps

printf 'MemTotal: 1048576 kB\nSwapTotal: 0 kB\n' > /tmp/meminfo
echo 198.51.100.7 > /tmp/dig-a
echo 203.0.113.99 > /tmp/public-ip
verify gabinete.example
check 'lista todos os problemas de uma vez' contains "$output" 'Memoria insuficiente'
check 'lista tambem o DNS' contains "$output" '198.51.100.7'
printf 'MemTotal: 4194304 kB\nSwapTotal: 0 kB\n' > /tmp/meminfo
rm /tmp/public-ip
echo 203.0.113.10 > /tmp/dig-a

MOCK_DISK_KB=5242880 verify gabinete.example
check 'disco insuficiente recusa' test "$status" = 1

reset
echo 198.51.100.7 > /tmp/dig-a
echo 203.0.113.99 > /tmp/public-ip
install gabinete.example admin@example.com
check 'instalador recusa com DNS errado' test "$status" = 1
check 'recusa nao deixa .env' absent /tmp/vps/.env
check 'recusa nao mostra erro de linha' lacks "$output" 'falhou na linha'

reset
install gabinete.example admin@example.com
check 'instalacao normal conclui' test "$status" = 0
check 'primeira instalacao mostra a password' contains "$output" 'Password inicial: Admin123'
check 'instalacao normal valida o certificado' lacks "$(cat /tmp/curl.log)" '--insecure'
check 'instalacao normal sem certificado interno' lacks "$(cat /tmp/vps/.env)" 'CADDY_TLS'

install gabinete.example
check 'repeticao conclui' test "$status" = 0
check 'repeticao nao imprime a password' lacks "$output" 'Admin123'
check 'repeticao indica onde a consultar' contains "$output" 'sudo sed -n'
install outro.example
check 'repeticao com outro dominio recusa' test "$status" = 1
install --teste
check 'instalacao real recusa --teste' test "$status" = 1
check 'instalacao real mantem o modo' lacks "$(cat /tmp/vps/.env)" 'INSTALL_MODE'

reset
install gabinete.home.arpa admin@example.com
check 'nome interno sem --teste recusa' test "$status" = 1
check 'nome interno sem --teste nao deixa .env' absent /tmp/vps/.env
install --teste gabinete.example
check '--teste com dominio real recusa' test "$status" = 1

reset
rm /tmp/dig-a
install --teste
check 'modo de teste conclui sem DNS' test "$status" = 0
check 'modo de teste usa o nome por omissao' contains "$(cat /tmp/vps/.env)" 'DOMAIN=gabineteflow.home.arpa'
check 'modo de teste fica registado' contains "$(cat /tmp/vps/.env)" 'INSTALL_MODE=teste'
check 'modo de teste usa certificado interno' contains "$(cat /tmp/vps/.env)" "CADDY_TLS='tls internal'"
check 'modo de teste contacta o proxy local' contains "$(cat /tmp/curl.log)" '--resolve gabineteflow.home.arpa:443:127.0.0.1'
check 'modo de teste indica a linha do hosts' contains "$output" '192.0.2.50 gabineteflow.home.arpa'
install
check 'repeticao mantem o modo de teste' test "$status" = 0
check 'repeticao continua a contactar o proxy local' contains "$(tail -n 1 /tmp/curl.log)" '--insecure'

reset
export MOCK_HTTPS_EXIT=22
output=$(sed 's/{1\.\.24}/{1..1}/; s/sleep 5/true/' /tmp/vps/instalar.sh > /tmp/vps/instalar-rapido.sh; ADMIN_PASSWORD=Admin123 bash /tmp/vps/instalar-rapido.sh gabinete.example admin@example.com </dev/null 2>&1)
status=$?
unset MOCK_HTTPS_EXIT
check 'HTTPS sem resposta falha' test "$status" = 1
check 'HTTPS sem resposta indica onde esta a password' contains "$output" 'sudo sed -n'
check 'HTTPS sem resposta nao imprime a password' lacks "$output" 'Admin123'
check 'HTTPS sem resposta conserva o .env' present /tmp/vps/.env

(( failures == 0 )) || { echo "$failures verificacao(oes) falharam." >&2; exit 1; }
echo 'Instalador: requisitos, modo de teste e credenciais verificados.'
