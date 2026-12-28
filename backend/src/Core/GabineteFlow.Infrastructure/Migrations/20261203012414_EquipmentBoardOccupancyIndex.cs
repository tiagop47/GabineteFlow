using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class EquipmentBoardOccupancyIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_Appointments_EquipmentBoardOccupancy",
                table: "Appointments",
                columns: new[] { "ClinicId", "EquipmentBusyUntilUtc" },
                filter: "\"EquipmentId\" IS NOT NULL"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Appointments_EquipmentBoardOccupancy",
                table: "Appointments"
            );
        }
    }
}
