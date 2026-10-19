-- Apply explicitly after operational migrations, as a PostgreSQL administrator, in the operational database.
-- Creates the permission group for the API runtime. Row-level security (migration TenantRowLevelSecurity)
-- only constrains roles that are neither table owner, superuser nor BYPASSRLS: the API must connect with a
-- dedicated LOGIN role in this group, while migrations keep using the owner. Provision the LOGIN
-- user/password through your secret manager.
DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'gabineteflow_runtime') THEN
        CREATE ROLE gabineteflow_runtime NOLOGIN NOSUPERUSER NOBYPASSRLS;
    END IF;
END
$$;

GRANT USAGE ON SCHEMA public TO gabineteflow_runtime;
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO gabineteflow_runtime;
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO gabineteflow_runtime;
-- The runtime never changes the schema or migration history.
REVOKE INSERT, UPDATE, DELETE ON "__EFMigrationsHistory" FROM gabineteflow_runtime;

-- Communications module (email, SMS, marketing): same database, its own schema. Transactional tables carry
-- row-level security like public; the platform ledgers (SMS credits, recipient reservations) are written only
-- by the module, and the credits ledger refuses UPDATE/DELETE by trigger.
GRANT USAGE ON SCHEMA communications TO gabineteflow_runtime;
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA communications TO gabineteflow_runtime;
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA communications TO gabineteflow_runtime;

-- Assign the group to a dedicated, non-owner LOGIN role:
-- CREATE ROLE <login> LOGIN PASSWORD '<secret>' NOSUPERUSER NOBYPASSRLS IN ROLE gabineteflow_runtime;
-- GRANT CONNECT ON DATABASE <database> TO <login>;
-- Re-run this script after migrations that add tables.
