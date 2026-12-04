-- Apply explicitly after operational migrations, as a PostgreSQL administrator, in the operational database.
-- Creates the permission group for the API runtime. The API connects with a dedicated LOGIN role in this
-- group (USAGE on the app schemas, no right to change them), while migrations keep using the owner. Provision the LOGIN user/password
-- through your secret manager.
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

-- Communications module (email, SMS, marketing): same database, its own schema. The platform ledgers (SMS
-- credits, recipient reservations) are written only by the module, and the credits ledger refuses
-- UPDATE/DELETE by trigger.
GRANT USAGE ON SCHEMA communications TO gabineteflow_runtime;
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA communications TO gabineteflow_runtime;
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA communications TO gabineteflow_runtime;

-- Fiscal events are append-only. The runtime reads configuration and updates processing state.
GRANT USAGE ON SCHEMA invoicing TO gabineteflow_runtime;
GRANT SELECT, INSERT, UPDATE ON invoicing.documents, invoicing.document_lines, invoicing.document_attempts TO gabineteflow_runtime;
GRANT SELECT, INSERT ON invoicing.document_events TO gabineteflow_runtime;
GRANT SELECT ON invoicing.settings TO gabineteflow_runtime;

-- Assign the group to a dedicated, non-owner LOGIN role:
-- CREATE ROLE <login> LOGIN PASSWORD '<secret>' NOSUPERUSER NOBYPASSRLS IN ROLE gabineteflow_runtime;
-- GRANT CONNECT ON DATABASE <database> TO <login>;
-- Re-run this script after migrations that add tables.
