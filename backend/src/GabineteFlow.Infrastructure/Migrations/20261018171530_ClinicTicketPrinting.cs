using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ClinicTicketPrinting : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "TicketWidthMm",
                table: "Clinics",
                type: "integer",
                nullable: false,
                defaultValue: 80);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Clinics_TicketWidthMm",
                table: "Clinics",
                sql: "\"TicketWidthMm\" BETWEEN 40 AND 210");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Clinics_TicketWidthMm",
                table: "Clinics");

            migrationBuilder.DropColumn(
                name: "TicketWidthMm",
                table: "Clinics");
        }
    }
}
