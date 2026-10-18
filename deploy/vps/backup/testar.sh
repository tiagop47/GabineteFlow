#!/usr/bin/env bash
# End-to-end check of the backup agent with disposable containers: PostgreSQL with the real migrations,
# an SFTP server and the agent. Simulates the Admin panel through SQL. Needs Docker, .NET SDK and dotnet-ef.
# Usage (from the repository root): bash deploy/vps/backup/testar.sh
set -Eeuo pipefail
export MSYS_NO_PATHCONV=1
# Git Bash on Windows: docker needs C:/... paths (pwd -W); elsewhere plain pwd.
host_path() { (cd -- "$1" && { pwd -W 2>/dev/null || pwd; }); }
root=$(host_path "$(dirname -- "${BASH_SOURCE[0]}")/../../..")
run=gfbk$RANDOM
work=$(host_path "$(mktemp -d)")
mkdir -p "$work"/{backups,keys,config,state,sftp}
failures=0
cleanup() {
    docker rm -f "$run-pg" "$run-sftp" "$run-agent" >/dev/null 2>&1 || true
    docker network rm "$run" >/dev/null 2>&1 || true
    rm -rf -- "$work"
}
trap cleanup EXIT
check() { # label regex value
    if [[ $3 =~ $2 ]]; then printf 'OK    %s\n' "$1"; else printf 'FALHA %s: %s\n' "$1" "$3"; failures=$((failures + 1)); fi
}

echo 'A gerar o schema a partir das migrations...'
(cd "$root/backend"
 dotnet ef migrations script --idempotent -p src/GabineteFlow.Infrastructure -s src/GabineteFlow.Infrastructure \
     -c ApplicationDbContext -o "$work/operational.sql" >/dev/null
 dotnet ef migrations script --idempotent -p src/GabineteFlow.Admin.Core -s src/GabineteFlow.Admin.Core \
     -c AdminDbContext -o "$work/admin.sql" >/dev/null)
docker build -q -t gabineteflow-backup:test "$root/deploy/vps/backup" >/dev/null

docker network create "$run" >/dev/null
docker run -d --name "$run-pg" --network "$run" -e POSTGRES_USER=gabineteflow -e POSTGRES_PASSWORD=pw \
    -e POSTGRES_DB=gabineteflow postgres:18 >/dev/null
until docker exec "$run-pg" pg_isready -U gabineteflow -d gabineteflow >/dev/null 2>&1; do sleep 1; done
sleep 2
psql() { docker exec -i "$run-pg" psql -X -q -v ON_ERROR_STOP=1 -U gabineteflow -d gabineteflow "$@"; }
value() { psql -tA -c "$1"; }
sed '1s/^\xEF\xBB\xBF//' "$work/operational.sql" | psql >/dev/null
sed '1s/^\xEF\xBB\xBF//' "$work/admin.sql" | psql >/dev/null
organization=$(cat /proc/sys/kernel/random/uuid 2>/dev/null || powershell -NoProfile -Command '[guid]::NewGuid().ToString()' | tr -d '\r')
psql >/dev/null <<SQL
INSERT INTO "Clinics" ("Id", "Name", "TimeZone") VALUES ('$organization', 'E2E', 'Europe/Lisbon');
INSERT INTO "ClinicOrganizations" ("ClinicId", "OrganizationId") VALUES ('$organization', '$organization');
INSERT INTO "Patients" ("Id", "OrganizationId", "Name", "Active", "CreatedAt", "Version")
VALUES (gen_random_uuid(), '$organization', 'Paciente E2E', true, now(), 1);
SQL

echo 'secret=1' > "$work/config/config.env"
echo pfx > "$work/config/data-protection.pfx"
echo '<key/>' > "$work/keys/key-1.xml"
docker run --rm --entrypoint age-keygen gabineteflow-backup:test 2>/dev/null > "$work/owner.key"
recipient=$(grep -o 'age1[a-z0-9]*' "$work/owner.key")

docker run -d --name "$run-agent" --network "$run" -e PGHOST="$run-pg" -e PGUSER=gabineteflow -e PGPASSWORD=pw \
    -e PGDATABASE=gabineteflow -e BACKUP_POLL_SECONDS=2 -v "$work/backups:/backups" -v "$work/keys:/data/keys:ro" \
    -v "$work/config:/config:ro" -v "$work/state:/state" gabineteflow-backup:test >/dev/null
for _ in $(seq 60); do agent_key=$(value "SELECT agent_public_key FROM admin.backup_policy" 2>/dev/null || true); [[ -n $agent_key ]] && break; sleep 1; done
check 'agente publica a chave SSH' '^ssh-ed25519 ' "$agent_key"
printf '%s\n' "$agent_key" > "$work/sftp/agent.pub"
docker run -d --name "$run-sftp" --network "$run" -v "$work/sftp/agent.pub:/home/backup/.ssh/keys/agent.pub:ro" \
    atmoz/sftp:alpine backup::1001::upload >/dev/null
sleep 4
wait_for() { local result; for _ in $(seq 90); do result=$(value "$1"); [[ -n $result ]] && { printf '%s' "$result"; return; }; sleep 1; done; printf 'TIMEOUT'; }
request_run() { psql -c "INSERT INTO admin.backup_runs (id, trigger, requested_by, status, requested_at, encrypted) VALUES (gen_random_uuid(), 'Manual', '$1', 'Requested', now(), false)"; }
finished() { wait_for "SELECT status || ' | ' || coalesce(message, '') || ' | ' || coalesce(destination_results, '') || ' | enc=' || encrypted FROM admin.backup_runs WHERE requested_by = '$1' AND status NOT IN ('Requested', 'Running')"; }

check 'arranque faz copia local com teste de restauro' 'Succeeded \| restore=true' \
    "$(wait_for "SELECT status || ' | restore=' || restore_verified FROM admin.backup_runs WHERE trigger = 'Schedule' AND status <> 'Running'")"

psql -c "INSERT INTO admin.backup_destinations (id, name, host, port, username, remote_directory, active, created_at, version, test_requested_at)
    VALUES ('11111111-1111-1111-1111-111111111111', 'SFTP', '$run-sftp', 22, 'backup', '/upload/gabineteflow', true, now(), 1, now())"
check 'primeiro teste so le a chave do destino' '^Chave do servidor lida \(SHA256:' \
    "$(wait_for "SELECT last_test_message FROM admin.backup_destinations WHERE last_test_at IS NOT NULL")"

request_run sem-cifra
check 'sem chave age nada sai da VPS' '^Succeeded \| Sem chave de cifra' "$(finished sem-cifra)"
check 'destino continua vazio' '^$' "$(docker exec "$run-sftp" ls /home/backup/upload)"

psql -c "UPDATE admin.backup_policy SET encryption_recipients = '$recipient', version = version + 1"
request_run sem-confirmacao
check 'chave do destino por confirmar bloqueia o envio' 'por confirmar' "$(finished sem-confirmacao)"

psql -c "UPDATE admin.backup_destinations SET host_key = observed_host_key, test_requested_at = now() + interval '1 second'"
sleep 2
check 'teste apos confirmar a chave escreve no destino' '^true Ligacao e escrita' \
    "$(wait_for "SELECT last_test_succeeded::text || ' ' || last_test_message FROM admin.backup_destinations WHERE last_test_at >= test_requested_at")"

docker exec "$run-sftp" sh -c 'mkdir -p /home/backup/upload/gabineteflow && cd /home/backup/upload/gabineteflow && touch gabineteflow-20200101T000000Z.tar.gz.age gabineteflow-20200101T000000Z.tar.gz.age.sha256 outro.txt && chown -R 1001 /home/backup/upload'
request_run cifrado
check 'copia cifrada enviada' '^Succeeded \|.*: enviado \| enc=t' "$(finished cifrado)"
remote=$(docker exec "$run-sftp" ls /home/backup/upload/gabineteflow | tr '\n' ' ')
check 'retencao remota apaga so copias antigas do agente' '^gabineteflow-2[0-9]{7}T[0-9]{6}Z\.tar\.gz\.age gabineteflow-.*\.sha256 outro\.txt $' "$remote"
check 'copia local cifrada, sem texto simples novo' '\.tar\.gz\.age' "$(ls "$work/backups")"

file=$(docker exec "$run-sftp" sh -c 'ls /home/backup/upload/gabineteflow/gabineteflow-*.tar.gz.age | head -1')
docker cp "$run-sftp:$file" "$work/remote.age"
docker run --rm -v "$work:/w" --entrypoint sh gabineteflow-backup:test -c \
    'age -d -i /w/owner.key -o /w/remote.tar.gz /w/remote.age && mkdir -p /w/x && tar -xzf /w/remote.tar.gz -C /w/x'
check 'arquivo decifra com a chave privada do proprietario' 'secret=1' "$(cat "$work/x/config.env")"
docker cp "$work/x/database.dump" "$run-pg:/tmp/restore.dump"
docker exec "$run-pg" createdb -U gabineteflow restored
docker exec "$run-pg" pg_restore -U gabineteflow -d restored /tmp/restore.dump
check 'dump restaurado tem os pacientes' 'Paciente E2E' "$(docker exec "$run-pg" psql -U gabineteflow -d restored -tAc 'SELECT "Name" FROM "Patients"')"

psql -c "UPDATE admin.backup_destinations SET host_key = 'ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOMqqnkVzrm0SdG6UOoqKLsabgH5C9okWi0dh2l9GKJl', test_requested_at = now() + interval '1 second'"
check 'chave do destino trocada e detetada' '^ALERTA' "$(wait_for "SELECT last_test_message FROM admin.backup_destinations WHERE last_test_message LIKE 'ALERTA%'")"
request_run chave-trocada
check 'envio com chave trocada falha e diz porque' 'outra chave' "$(finished chave-trocada)"

if (( failures > 0 )); then
    echo "$failures verificacao(oes) falharam. Registo do agente:"
    docker logs "$run-agent" 2>&1 | tail -30
    exit 1
fi
echo 'Todas as verificacoes do agente de backup passaram.'
