using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GabineteFlow.Infrastructure.Migrations;

/// <summary>Second isolation barrier behind the EF query filters: PostgreSQL row-level security
/// scoped by app.organization_id (set by TenantSessionInterceptor). Owners and superusers bypass
/// RLS, so it only constrains a dedicated runtime role (deploy/vps/app-runtime-role.sql).
/// ClinicOrganizations stays unrestricted: it holds ids only and is written by administrative provisioning.</summary>
[DbContext(typeof(ApplicationDbContext))]
[Migration("20261018180000_TenantRowLevelSecurity")]
public sealed class TenantRowLevelSecurity : Migration
{
    public static IReadOnlyList<string> OrganizationTables { get; } =
    [
        "Patients",
        "StaffMembers",
        "PractitionerStaffLinks",
        "Appointments",
        "CashMovements",
        "ClinicalRecords",
        "CustomerReferences",
        "outbox_messages",
    ];

    public static IReadOnlyList<string> ClinicTables { get; } =
    [
        "Services",
        "Practitioners",
        "CatalogTypes",
        "AuditEntries",
        "IdempotencyRecords",
        "PractitionerAvailability",
    ];

    private const string TenantClinics =
        """SELECT "ClinicId" FROM "ClinicOrganizations" WHERE "OrganizationId" = gf_tenant_organization()""";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            CREATE FUNCTION gf_tenant_bypass() RETURNS boolean LANGUAGE sql STABLE
              AS $$ SELECT coalesce(current_setting('app.tenant_bypass', true), '') = 'on' $$;
            CREATE FUNCTION gf_tenant_organization() RETURNS uuid LANGUAGE sql STABLE
              AS $$ SELECT nullif(current_setting('app.organization_id', true), '')::uuid $$;
            """
        );
        foreach (var table in OrganizationTables)
            Protect(migrationBuilder, table, "\"OrganizationId\" = gf_tenant_organization()");
        foreach (var table in ClinicTables)
            Protect(migrationBuilder, table, $"\"ClinicId\" IN ({TenantClinics})");

        // A new clinic is inserted before its ClinicOrganizations row, so INSERT cannot be checked
        // against ownership; reading and updating still require it. No DELETE policy: denied.
        migrationBuilder.Sql(
            $"""
            ALTER TABLE "Clinics" ENABLE ROW LEVEL SECURITY;
            CREATE POLICY tenant_read ON "Clinics" FOR SELECT
              USING (gf_tenant_bypass() OR "Id" IN ({TenantClinics}));
            CREATE POLICY tenant_update ON "Clinics" FOR UPDATE
              USING (gf_tenant_bypass() OR "Id" IN ({TenantClinics}))
              WITH CHECK (gf_tenant_bypass() OR "Id" IN ({TenantClinics}));
            CREATE POLICY tenant_insert ON "Clinics" FOR INSERT WITH CHECK (true);
            """
        );
    }

    private static void Protect(MigrationBuilder migrationBuilder, string table, string predicate) =>
        migrationBuilder.Sql(
            $"""
            ALTER TABLE "{table}" ENABLE ROW LEVEL SECURITY;
            CREATE POLICY tenant_isolation ON "{table}"
              USING (gf_tenant_bypass() OR {predicate})
              WITH CHECK (gf_tenant_bypass() OR {predicate});
            """
        );

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        foreach (var table in OrganizationTables.Concat(ClinicTables))
            migrationBuilder.Sql(
                $"""
                DROP POLICY tenant_isolation ON "{table}";
                ALTER TABLE "{table}" DISABLE ROW LEVEL SECURITY;
                """
            );
        migrationBuilder.Sql(
            """
            DROP POLICY tenant_read ON "Clinics";
            DROP POLICY tenant_update ON "Clinics";
            DROP POLICY tenant_insert ON "Clinics";
            ALTER TABLE "Clinics" DISABLE ROW LEVEL SECURITY;
            DROP FUNCTION gf_tenant_organization();
            DROP FUNCTION gf_tenant_bypass();
            """
        );
    }
}
