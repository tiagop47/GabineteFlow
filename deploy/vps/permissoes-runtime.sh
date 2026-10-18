#!/usr/bin/env bash
# Grants the API runtime login (gabineteflow_app) DML-only access through the gabineteflow_runtime group.
# Unlike the owner used by migrations, this role is subject to row-level security between organizations.
# Idempotent: run after every migration and after a restore. The password comes from .env (APP_DB_PASSWORD).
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
compose=(docker compose --project-name gabineteflow-vps --env-file "$directory/.env" -f "$directory/compose.yaml")
psql=("${compose[@]}" exec -T postgres psql -v ON_ERROR_STOP=1 --quiet -U gabineteflow -d gabineteflow)

"${psql[@]}" < "$directory/app-runtime-role.sql"
# The password travels as an environment variable, never as a command-line argument.
"${compose[@]}" exec -T -e APP_DB_PASSWORD postgres psql -v ON_ERROR_STOP=1 --quiet -U gabineteflow -d gabineteflow <<'SQL'
\getenv app_password APP_DB_PASSWORD
SELECT format(
    CASE WHEN EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'gabineteflow_app')
        THEN 'ALTER ROLE gabineteflow_app LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS PASSWORD %L'
        ELSE 'CREATE ROLE gabineteflow_app LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS PASSWORD %L'
    END, :'app_password') \gexec
GRANT gabineteflow_runtime TO gabineteflow_app;
GRANT CONNECT ON DATABASE gabineteflow TO gabineteflow_app;
SQL
echo 'Permissoes do papel de runtime aplicadas.'
