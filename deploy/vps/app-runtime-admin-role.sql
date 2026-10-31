-- Apply after the Admin panel migrations, as a PostgreSQL administrator, after app-runtime-role.sql.
-- What the API needs from the Admin schema, table by table. Anything else (platform accounts, backups, modules)
-- stays out of reach of the runtime role. The admin schema has no row-level security: one company per VPS.
GRANT USAGE ON SCHEMA admin TO gabineteflow_runtime;

-- TeamAdministrationService: leadership and subscription checks, establishments and memberships.
GRANT SELECT ON admin.organizations, admin.organization_leaders TO gabineteflow_runtime;
GRANT SELECT, INSERT, UPDATE ON admin.establishments, admin.establishment_accesses TO gabineteflow_runtime;
GRANT INSERT ON admin.commercial_audit_entries TO gabineteflow_runtime;
-- SELECT ... FOR UPDATE needs UPDATE on one column; Id never changes, so the plan and its dates stay read-only.
GRANT SELECT, UPDATE ("Id") ON admin.subscriptions TO gabineteflow_runtime;

-- StoredSmsAccountSource and TenantAwareXdService: each company's own connections.
GRANT SELECT ON admin.integration_connections, admin.establishment_integrations TO gabineteflow_runtime;

-- PlatformErrorService: unhandled errors reach the panel; only the panel reads them.
GRANT INSERT ON admin.platform_errors TO gabineteflow_runtime;
