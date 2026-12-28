using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class OnlineBookingEquipmentPhotos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_OnlineBookingPhotos_Practitioners_ClinicId_PractitionerId",
                table: "OnlineBookingPhotos"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddForeignKey(
                name: "FK_OnlineBookingPhotos_Practitioners_ClinicId_PractitionerId",
                table: "OnlineBookingPhotos",
                columns: new[] { "ClinicId", "PractitionerId" },
                principalTable: "Practitioners",
                principalColumns: new[] { "ClinicId", "Id" },
                onDelete: ReferentialAction.Restrict
            );
        }
    }
}
