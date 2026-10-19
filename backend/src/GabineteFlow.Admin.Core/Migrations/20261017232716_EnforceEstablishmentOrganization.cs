using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Admin.Core.Migrations
{
    /// <inheritdoc />
    public partial class EnforceEstablishmentOrganization : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_establishment_accesses_establishments_EstablishmentId",
                schema: "admin",
                table: "establishment_accesses"
            );

            migrationBuilder.AddUniqueConstraint(
                name: "AK_establishments_OrganizationId_Id",
                schema: "admin",
                table: "establishments",
                columns: new[] { "OrganizationId", "Id" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_establishment_accesses_OrganizationId_EstablishmentId",
                schema: "admin",
                table: "establishment_accesses",
                columns: new[] { "OrganizationId", "EstablishmentId" }
            );

            migrationBuilder.AddForeignKey(
                name: "FK_establishment_accesses_establishments_OrganizationId_Establ~",
                schema: "admin",
                table: "establishment_accesses",
                columns: new[] { "OrganizationId", "EstablishmentId" },
                principalSchema: "admin",
                principalTable: "establishments",
                principalColumns: new[] { "OrganizationId", "Id" },
                onDelete: ReferentialAction.Restrict
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_establishment_accesses_establishments_OrganizationId_Establ~",
                schema: "admin",
                table: "establishment_accesses"
            );

            migrationBuilder.DropUniqueConstraint(
                name: "AK_establishments_OrganizationId_Id",
                schema: "admin",
                table: "establishments"
            );

            migrationBuilder.DropIndex(
                name: "IX_establishment_accesses_OrganizationId_EstablishmentId",
                schema: "admin",
                table: "establishment_accesses"
            );

            migrationBuilder.AddForeignKey(
                name: "FK_establishment_accesses_establishments_EstablishmentId",
                schema: "admin",
                table: "establishment_accesses",
                column: "EstablishmentId",
                principalSchema: "admin",
                principalTable: "establishments",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict
            );
        }
    }
}
