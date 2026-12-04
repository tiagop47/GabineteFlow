#!/usr/bin/env bash
# Grants the API logins their access: gabineteflow_app (DML through gabineteflow_runtime: USAGE on the app schemas,
# no right to change them, unlike the owner used by migrations; no RLS, queries filter by clinic/company) and gabineteflow_entitlements (read-only access decisions).
# Idempotent: run after the operational and Admin migrations and after a restore. Passwords come from .env.
set -Eeuo pipefail
umask 077
[[ $EUID == 0 ]] || { echo 'Execute com sudo.' >&2; exit 1; }
directory=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
cd "$directory"
[[ -f .env ]] || { echo 'Instalacao nao configurada.' >&2; exit 1; }
set -a
. ./.env
set +a
[[ ${APP_DB_PASSWORD:-} =~ ^[0-9a-f]{64}$ ]] || { echo 'APP_DB_PASSWORD em falta ou invalida no .env.' >&2; exit 1; }
[[ ${ENTITLEMENTS_DB_PASSWORD:-} =~ ^[0-9a-f]{64}$ ]] || { echo 'ENTITLEMENTS_DB_PASSWORD em falta ou invalida no .env.' >&2; exit 1; }
compose=(docker compose --project-name gabineteflow-vps --env-file "$directory/.env" -f "$directory/compose.yaml")
psql=("${compose[@]}" exec -T postgres psql -v ON_ERROR_STOP=1 --quiet -U gabineteflow -d gabineteflow)

"${psql[@]}" < "$directory/app-runtime-role.sql"
"${psql[@]}" < "$directory/app-runtime-admin-role.sql"
"${psql[@]}" < "$directory/entitlements-read-role.sql"
# Passwords travel as environment variables, never as command-line arguments.
"${compose[@]}" exec -T -e APP_DB_PASSWORD -e ENTITLEMENTS_DB_PASSWORD postgres psql -v ON_ERROR_STOP=1 --quiet -U gabineteflow -d gabineteflow <<'SQL'
\getenv app_password APP_DB_PASSWORD
\getenv entitlements_password ENTITLEMENTS_DB_PASSWORD
SELECT format(
    CASE WHEN EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'gabineteflow_app')
        THEN 'ALTER ROLE gabineteflow_app LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS PASSWORD %L'
        ELSE 'CREATE ROLE gabineteflow_app LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS PASSWORD %L'
    END, :'app_password') \gexec
GRANT gabineteflow_runtime TO gabineteflow_app;
GRANT CONNECT ON DATABASE gabineteflow TO gabineteflow_app;
SELECT format(
    CASE WHEN EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'gabineteflow_entitlements')
        THEN 'ALTER ROLE gabineteflow_entitlements LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS PASSWORD %L'
        ELSE 'CREATE ROLE gabineteflow_entitlements LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS PASSWORD %L'
    END, :'entitlements_password') \gexec
GRANT gabineteflow_entitlements_reader TO gabineteflow_entitlements;
GRANT CONNECT ON DATABASE gabineteflow TO gabineteflow_entitlements;
-- A stuck query or forgotten transaction of the API cannot hold locks forever. Only the API logins: the owner
-- used by migrations, pg_dump and the restore test keeps no limit. Applies to new connections.
ALTER ROLE gabineteflow_app SET statement_timeout = '30s';
ALTER ROLE gabineteflow_app SET idle_in_transaction_session_timeout = '60s';
ALTER ROLE gabineteflow_entitlements SET statement_timeout = '10s';
ALTER ROLE gabineteflow_entitlements SET idle_in_transaction_session_timeout = '30s';
SQL
echo 'Permissoes dos papeis da API aplicadas.'
