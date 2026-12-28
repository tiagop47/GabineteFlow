using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class RemoveMultiCompanyIsolation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // One company per installation: row-level security between companies protected nothing.
            migrationBuilder.Sql(
                """
                DO $$
                DECLARE r record;
                BEGIN
                    FOR r IN SELECT schemaname, tablename, policyname FROM pg_policies
                             WHERE schemaname IN ('public', 'communications')
                    LOOP
                        EXECUTE format('DROP POLICY %I ON %I.%I', r.policyname, r.schemaname, r.tablename);
                    END LOOP;
                    FOR r IN SELECT n.nspname, c.relname FROM pg_class c
                             JOIN pg_namespace n ON n.oid = c.relnamespace
                             WHERE c.relkind = 'r' AND (c.relrowsecurity OR c.relforcerowsecurity)
                               AND n.nspname IN ('public', 'communications')
                    LOOP
                        EXECUTE format('ALTER TABLE %I.%I NO FORCE ROW LEVEL SECURITY, DISABLE ROW LEVEL SECURITY', r.nspname, r.relname);
                    END LOOP;
                END
                $$;
                DROP FUNCTION IF EXISTS public.gf_tenant_organization();
                DROP FUNCTION IF EXISTS public.gf_tenant_bypass();
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Policies are not restored: an installation holds a single company. The helper functions are,
            // because earlier migrations call them when replayed after this rollback.
            migrationBuilder.Sql(
                """
                CREATE OR REPLACE FUNCTION public.gf_tenant_bypass() RETURNS boolean LANGUAGE sql STABLE
                  AS $$ SELECT coalesce(current_setting('app.tenant_bypass', true), '') = 'on' $$;
                CREATE OR REPLACE FUNCTION public.gf_tenant_organization() RETURNS uuid LANGUAGE sql STABLE
                  AS $$ SELECT nullif(current_setting('app.organization_id', true), '')::uuid $$;
                """
            );
        }
    }
}
