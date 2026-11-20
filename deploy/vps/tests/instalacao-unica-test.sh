#!/usr/bin/env bash
# The real instalar.sh and atualizar.sh, real images, PostgreSQL logins and a browser. They run in a Ubuntu container
# driving the host's Docker: only systemd is simulated. Publishes ports 80, 443 and 7241 while it runs.
# Requires Docker, internet access and the frontend Playwright dependencies (GF_BROWSER_CHANNEL=msedge on Windows).
set -Eeuo pipefail
export MSYS_NO_PATHCONV=1
host_path() { (cd -- "$1" && { pwd -W 2>/dev/null || pwd; }); }
root=$(host_path "$(dirname -- "${BASH_SOURCE[0]}")/../../..")
project=gabineteflow-vps
runner=gf-instalacao-unica-runner
# The same path on the Docker host and in the runner: compose resolves bind mounts in one and mounts them in the other.
# On the data disk: on Docker Desktop, other host paths are small and the disk check would refuse them.
shared=/var/lib/docker/gf-instalacao-unica-test
vps=$shared/deploy/vps
domain=instalacao-unica.home.arpa
panel_password=PainelEnsaio${RANDOM}123
if [[ -n $(docker ps -aq --filter "label=com.docker.compose.project=$project")$(docker volume ls -q --filter "label=com.docker.compose.project=$project") ]]; then
    echo "Ja existem recursos do projeto $project neste Docker; este teste nao lhes toca." >&2
    exit 1
fi
cleanup() {
    status=$?
    if (( status != 0 )); then
        docker logs --tail 40 "$project-app-1" 2>&1 || true
        docker logs --tail 40 "$project-admin-1" 2>&1 || true
    fi
    # Only what this run created: the check above refused any existing resource of this project.
    mapfile -t containers < <(docker ps -aq --filter "label=com.docker.compose.project=$project")
    (( ${#containers[@]} == 0 )) || docker rm -fv "${containers[@]}" >/dev/null 2>&1 || true
    mapfile -t volumes < <(docker volume ls -q --filter "label=com.docker.compose.project=$project")
    (( ${#volumes[@]} == 0 )) || docker volume rm "${volumes[@]}" >/dev/null 2>&1 || true
    docker network rm "${project}_private" >/dev/null 2>&1 || true
    docker exec "$runner" rm -rf "$shared" >/dev/null 2>&1 || true
    docker rm -f "$runner" >/dev/null 2>&1 || true
    exit "$status"
}
trap cleanup EXIT

docker rm -f "$runner" >/dev/null 2>&1 || true
docker run -d --name "$runner" --network host -v /var/run/docker.sock:/var/run/docker.sock -v "$shared:$shared" \
    ubuntu:24.04 sleep infinity >/dev/null
in_runner() { docker exec -i -e GF_SYSTEMD_DIR=/tmp/fake-systemd -e GF_MEMINFO=/tmp/meminfo "$@"; }
# The working tree as a release would have it, without ignored files such as .env.
(cd "$root" && git ls-files -co --exclude-standard | grep -vxFf <(git ls-files -d) | tr '\n' '\0' | tar --null -T - -cf -) \
    | docker exec -i "$runner" tar -xf - -C "$shared"
in_runner "$runner" bash -s <<'SETUP'
set -e
export DEBIAN_FRONTEND=noninteractive
apt-get update -qq
apt-get install -y -qq --no-install-recommends ca-certificates docker.io docker-buildx docker-compose-v2 openssl curl cron bind9-dnsutils iproute2 >/dev/null
printf '#!/bin/sh\nexit 0\n' > /usr/local/bin/systemctl
chmod +x /usr/local/bin/systemctl
mkdir -p /tmp/fake-systemd
printf 'MemTotal: 4194304 kB\nSwapTotal: 0 kB\n' > /tmp/meminfo
SETUP

echo '--- Instalacao'
output=$(in_runner -e ADMIN_USERNAME=dono -e ADMIN_PASSWORD="$panel_password" "$runner" bash "$vps/instalar.sh" --teste "$domain" </dev/null 2>&1) \
    || { printf '%s\n' "$output" | tail -40; exit 1; }
printf '%s\n' "$output" | tail -12 | sed "s/$panel_password/***/"
grep -Fq "Password: $panel_password" <<<"$output" || { echo 'A password do painel nao foi mostrada.'; exit 1; }
! in_runner "$runner" grep -Fq "$panel_password" "$vps/.env" || { echo 'A password do painel ficou no .env.'; exit 1; }

check_database() {
    echo '--- Permissoes PostgreSQL'
    docker exec -i "$project-postgres-1" psql -X -q -v ON_ERROR_STOP=1 -U gabineteflow -d gabineteflow <<'SQL'
\set QUIET on
\pset format unaligned
\pset tuples_only on
CREATE FUNCTION pg_temp.expect(actual boolean, label text) RETURNS void LANGUAGE plpgsql AS $$
BEGIN
    IF actual IS NOT TRUE THEN RAISE EXCEPTION 'FALHA: %', label; END IF;
END $$;
SELECT pg_temp.expect(NOT rolsuper AND NOT rolbypassrls AND NOT rolcreaterole AND NOT rolcreatedb, rolname || ' sem privilegios') FROM pg_roles WHERE rolname IN ('gabineteflow_app', 'gabineteflow_entitlements');
SELECT pg_temp.expect(count(*) = 2, 'logins criados') FROM pg_roles WHERE rolname IN ('gabineteflow_app', 'gabineteflow_entitlements') AND rolcanlogin;
-- Runtime: what the API needs and nothing else.
SELECT pg_temp.expect(has_table_privilege('gabineteflow_app', t, 'SELECT'), 'runtime le ' || t) FROM unnest(ARRAY['admin.organizations','admin.organization_leaders','admin.establishments','admin.establishment_accesses','admin.subscriptions','admin.integration_connections','admin.establishment_integrations']) t;
SELECT pg_temp.expect(has_table_privilege('gabineteflow_app', t, 'INSERT'), 'runtime escreve ' || t) FROM unnest(ARRAY['admin.establishments','admin.establishment_accesses','admin.commercial_audit_entries','admin.platform_errors']) t;
SELECT pg_temp.expect(NOT has_table_privilege('gabineteflow_app', t, 'SELECT'), 'runtime nao le ' || t) FROM unnest(ARRAY['admin.platform_administrators','admin.backup_policy','admin.backup_destinations','admin.commercial_audit_entries','admin.platform_errors','admin.subscription_modules']) t;
SELECT pg_temp.expect(NOT has_table_privilege('gabineteflow_app', t, 'INSERT') AND NOT has_table_privilege('gabineteflow_app', t, 'UPDATE') AND NOT has_table_privilege('gabineteflow_app', t, 'DELETE'), 'runtime nao altera ' || t) FROM unnest(ARRAY['admin.organizations','admin.organization_leaders','admin.integration_connections']) t;
SELECT pg_temp.expect(NOT has_column_privilege('gabineteflow_app', 'admin.subscriptions', c, 'UPDATE'), 'runtime nao altera a subscricao: ' || c) FROM unnest(ARRAY['Status','CurrentPeriodEnd','MaxActiveUsers']) c;
SELECT pg_temp.expect(NOT has_table_privilege('gabineteflow_app', 'admin.establishments', 'DELETE'), 'runtime nao apaga gabinetes');
SELECT pg_temp.expect(NOT has_schema_privilege('gabineteflow_app', 'public', 'CREATE') AND NOT has_schema_privilege('gabineteflow_app', 'admin', 'CREATE'), 'runtime nao cria tabelas');
-- Entitlements: read-only on the six tables, never the credentials.
SELECT pg_temp.expect(has_table_privilege('gabineteflow_entitlements', t, 'SELECT') AND NOT has_table_privilege('gabineteflow_entitlements', t, 'UPDATE'), 'entitlements so le ' || t) FROM unnest(ARRAY['admin.organizations','admin.establishments','admin.establishment_accesses','admin.organization_leaders','admin.subscriptions','admin.subscription_modules']) t;
SELECT pg_temp.expect(NOT has_table_privilege('gabineteflow_entitlements', t, 'SELECT'), 'entitlements nao le ' || t) FROM unnest(ARRAY['admin.integration_connections','admin.platform_administrators','public."Patients"','public."AspNetUsers"']) t;
SQL
    # As the runtime login itself, rolled back: what grants alone cannot show.
    docker exec -i "$project-postgres-1" psql -X -q -v ON_ERROR_STOP=1 -U gabineteflow_app -d gabineteflow <<'SQL'
BEGIN;
SELECT 1 FROM admin.subscriptions FOR UPDATE;
SELECT count(*) FROM admin.integration_connections;
INSERT INTO admin.platform_errors SELECT * FROM json_populate_record(NULL::admin.platform_errors, json_build_object('Id', gen_random_uuid(), 'CreatedAt', now(), 'Message', 'teste', 'ExceptionType', 'teste', 'Path', '/', 'HttpMethod', 'GET', 'StatusCode', 500, 'IsResolved', false));
ROLLBACK;
SQL
    echo 'OK    permissoes dos logins da API'
}
check_database

binding=$(docker inspect --format '{{(index (index .HostConfig.PortBindings "8443/tcp") 0).HostIp}}' "$project-admin-1")
[[ $binding == 127.0.0.1 ]] || { echo 'Painel publicado fora de loopback.'; exit 1; }
[[ -z $(docker inspect --format '{{range .Mounts}}{{.Source}} {{end}}' "$project-admin-1" | grep -F docker.sock) ]] || { echo 'Painel com socket Docker.'; exit 1; }
echo 'OK    painel so em loopback, sem socket Docker'

mkdir -p "$root/.local/deployment-tests"
work=$(host_path "$(mktemp -d "$root/.local/deployment-tests/instalacao-unica.XXXXXX")")
echo '--- Painel e aplicacao num navegador'
node "$root/deploy/vps/tests/instalacao-unica-browser-test.cjs" first "$domain" dono "$panel_password" "$work/state.json"

echo '--- Repeticao do instalador'
in_runner "$runner" bash "$vps/instalar.sh" </dev/null >/dev/null 2>&1 || { echo 'A repeticao falhou.'; exit 1; }
check_database
node "$root/deploy/vps/tests/instalacao-unica-browser-test.cjs" again "$domain" dono "$panel_password" "$work/state.json"

echo '--- Atualizacao'
revision=$(printf '%040d' 4)
in_runner -e DEPLOY_REVISION="$revision" "$runner" bash "$vps/atualizar.sh" </dev/null 2>&1 | tail -3
[[ $(docker inspect --format '{{.Config.Image}}' "$project-admin-1") == "gabineteflow-admin:$revision" ]] \
    || { echo 'O painel nao passou para a nova revisao.'; exit 1; }
check_database
node "$root/deploy/vps/tests/instalacao-unica-browser-test.cjs" again "$domain" dono "$panel_password" "$work/state.json"
rm -rf -- "$work"
echo 'Instalacao unica: empresa, lider, equipa, segundo gabinete, repeticao e atualizacao verificados.'
