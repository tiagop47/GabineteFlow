using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Admin.Core.Migrations
{
    /// <inheritdoc />
    public partial class AdminConcurrencyGuards : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_subscription_modules_SubscriptionId_ModuleCode_Establishmen~",
                schema: "admin",
                table: "subscription_modules"
            );

            migrationBuilder.AddColumn<int>(
                name: "Version",
                schema: "admin",
                table: "organizations",
                type: "integer",
                nullable: false,
                defaultValue: 1
            );

            migrationBuilder.AddColumn<int>(
                name: "Version",
                schema: "admin",
                table: "integration_connections",
                type: "integer",
                nullable: false,
                defaultValue: 1
            );

            migrationBuilder.AddColumn<int>(
                name: "Version",
                schema: "admin",
                table: "establishments",
                type: "integer",
                nullable: false,
                defaultValue: 1
            );

            // Keep effective entitlement and use a stable tie-break for duplicate legacy rows.
            migrationBuilder.Sql(
                """
                WITH ranked AS (
                    SELECT "Id", row_number() OVER (
                        PARTITION BY "SubscriptionId", "ModuleCode", "EstablishmentId"
                        ORDER BY "Active" DESC, "EnabledAt", "Id"
                    ) AS position
                    FROM admin.subscription_modules
                )
                DELETE FROM admin.subscription_modules m
                USING ranked r WHERE r."Id" = m."Id" AND r.position > 1;
                """
            );

            migrationBuilder
                .CreateIndex(
                    name: "IX_subscription_modules_SubscriptionId_ModuleCode_Establishmen~",
                    schema: "admin",
                    table: "subscription_modules",
                    columns: new[] { "SubscriptionId", "ModuleCode", "EstablishmentId" },
                    unique: true
                )
                .Annotation("Npgsql:NullsDistinct", false);

            // Match StoredSmsAccountSource: retain the newest non-archived account for each company.
            migrationBuilder.Sql(
                """
                WITH ranked AS (
                    SELECT "Id", row_number() OVER (
                        PARTITION BY "OrganizationId" ORDER BY "CreatedAt" DESC, "Id" DESC
                    ) AS position
                    FROM admin.integration_connections
                    WHERE "Provider" = 'USendit' AND "Status" <> 'Archived'
                )
                UPDATE admin.integration_connections c SET "Status" = 'Archived'
                FROM ranked r WHERE r."Id" = c."Id" AND r.position > 1;
                """
            );

            migrationBuilder.CreateIndex(
                name: "IX_integration_connections_ActiveUSenditPerOrg",
                schema: "admin",
                table: "integration_connections",
                column: "OrganizationId",
                unique: true,
                filter: "\"Provider\" = 'USendit' AND \"Status\" <> 'Archived'"
            );

            // Prefer the usable XD link and its most recent recorded assignment. Older data may lack audit.
            migrationBuilder.Sql(
                """
                WITH duplicates AS (
                    SELECT "EstablishmentId"
                    FROM admin.establishment_integrations
                    GROUP BY "EstablishmentId" HAVING count(*) > 1
                ), ranked AS (
                    SELECT m."EstablishmentId", m."IntegrationConnectionId", row_number() OVER (
                        PARTITION BY m."EstablishmentId"
                        ORDER BY (
                            c."Provider" = 'Xd' AND c."Status" <> 'Archived'
                            AND c."OrganizationId" = e."OrganizationId"
                        ) DESC NULLS LAST, assignment."CreatedAt" DESC NULLS LAST,
                        c."CreatedAt" DESC NULLS LAST, m."IntegrationConnectionId" DESC
                    ) AS position
                    FROM duplicates d
                    JOIN admin.establishment_integrations m USING ("EstablishmentId")
                    LEFT JOIN admin.establishments e ON e."Id" = m."EstablishmentId"
                    LEFT JOIN admin.integration_connections c ON c."Id" = m."IntegrationConnectionId"
                    LEFT JOIN LATERAL (
                        SELECT a."CreatedAt"
                        FROM admin.commercial_audit_entries a
                        WHERE a."TargetId" = m."IntegrationConnectionId"
                          AND a."TargetType" = 'IntegrationConnection'
                          AND a."Action" = 'Integration.Assigned'
                          AND a."Details" = 'EstablishmentId=' || m."EstablishmentId"::text
                        ORDER BY a."CreatedAt" DESC
                        LIMIT 1
                    ) assignment ON true
                )
                DELETE FROM admin.establishment_integrations m USING ranked r
                WHERE m."EstablishmentId" = r."EstablishmentId"
                  AND m."IntegrationConnectionId" = r."IntegrationConnectionId" AND r.position > 1;
                """
            );

            migrationBuilder.CreateIndex(
                name: "IX_establishment_integrations_EstablishmentId",
                schema: "admin",
                table: "establishment_integrations",
                column: "EstablishmentId",
                unique: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Schema only. Downgrading must not reintroduce duplicate grants or integration links.
            migrationBuilder.DropIndex(
                name: "IX_subscription_modules_SubscriptionId_ModuleCode_Establishmen~",
                schema: "admin",
                table: "subscription_modules"
            );

            migrationBuilder.DropIndex(
                name: "IX_integration_connections_ActiveUSenditPerOrg",
                schema: "admin",
                table: "integration_connections"
            );

            migrationBuilder.DropIndex(
                name: "IX_establishment_integrations_EstablishmentId",
                schema: "admin",
                table: "establishment_integrations"
            );

            migrationBuilder.DropColumn(name: "Version", schema: "admin", table: "organizations");

            migrationBuilder.DropColumn(name: "Version", schema: "admin", table: "integration_connections");

            migrationBuilder.DropColumn(name: "Version", schema: "admin", table: "establishments");

            migrationBuilder.CreateIndex(
                name: "IX_subscription_modules_SubscriptionId_ModuleCode_Establishmen~",
                schema: "admin",
                table: "subscription_modules",
                columns: new[] { "SubscriptionId", "ModuleCode", "EstablishmentId" },
                unique: true
            );
        }
    }
}
