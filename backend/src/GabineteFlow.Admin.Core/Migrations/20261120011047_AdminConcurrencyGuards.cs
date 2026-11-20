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

            migrationBuilder
                .CreateIndex(
                    name: "IX_subscription_modules_SubscriptionId_ModuleCode_Establishmen~",
                    schema: "admin",
                    table: "subscription_modules",
                    columns: new[] { "SubscriptionId", "ModuleCode", "EstablishmentId" },
                    unique: true
                )
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_integration_connections_ActiveUSenditPerOrg",
                schema: "admin",
                table: "integration_connections",
                column: "OrganizationId",
                unique: true,
                filter: "\"Provider\" = 'USendit' AND \"Status\" <> 'Archived'"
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
