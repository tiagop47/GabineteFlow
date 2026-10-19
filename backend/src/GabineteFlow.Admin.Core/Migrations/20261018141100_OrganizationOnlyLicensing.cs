using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Admin.Core.Migrations
{
    /// <inheritdoc />
    public partial class OrganizationOnlyLicensing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM admin.subscription_modules WHERE "Active"
                        AND ("Scope" <> 'Organization' OR "EstablishmentId" IS NOT NULL)) THEN
                        RAISE EXCEPTION 'Active workspace-scoped modules require explicit organization licensing review. No licenses or ownership mappings were changed.';
                    END IF;
                END $$;
                """
            );
            migrationBuilder.AddCheckConstraint(
                name: "module_organization_scope",
                schema: "admin",
                table: "subscription_modules",
                sql: "NOT \"Active\" OR (\"Scope\" = 'Organization' AND \"EstablishmentId\" IS NULL)"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "module_organization_scope",
                schema: "admin",
                table: "subscription_modules"
            );
        }
    }
}
