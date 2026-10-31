-- Apply explicitly after administrative schema migrations, as a PostgreSQL administrator.
-- This creates a permission group only; permissoes-runtime.sh creates the LOGIN and adds it to the group.
-- Never use the migration owner/superuser for ConnectionStrings:Entitlements.
DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'gabineteflow_entitlements_reader') THEN
        CREATE ROLE gabineteflow_entitlements_reader NOLOGIN;
    END IF;
END
$$;

GRANT USAGE ON SCHEMA admin TO gabineteflow_entitlements_reader;
GRANT SELECT ON admin.organizations, admin.establishments,
    admin.establishment_accesses, admin.organization_leaders, admin.subscriptions, admin.subscription_modules
    TO gabineteflow_entitlements_reader;

-- Do not grant access to integration credentials, audit details or operational tables.
