using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PortalRequestOwnership : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PortalRequestOwnerId",
                table: "Appointments",
                type: "character varying(450)",
                maxLength: 450,
                nullable: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_Appointments_ClinicId_PortalRequestOwnerId_StartsAt_Id",
                table: "Appointments",
                columns: new[] { "ClinicId", "PortalRequestOwnerId", "StartsAt", "Id" },
                filter: "\"PortalRequestOwnerId\" IS NOT NULL"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Appointments_ClinicId_PortalRequestOwnerId_StartsAt_Id",
                table: "Appointments"
            );

            migrationBuilder.DropColumn(name: "PortalRequestOwnerId", table: "Appointments");
        }
    }
}
