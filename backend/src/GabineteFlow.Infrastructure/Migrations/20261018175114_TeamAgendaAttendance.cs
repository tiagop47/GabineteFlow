using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class TeamAgendaAttendance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Attendance",
                table: "Appointments",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Expected");

            migrationBuilder.AddCheckConstraint(
                name: "appointment_attendance",
                table: "Appointments",
                sql: "\"Attendance\" IN ('Expected','Arrived','InService')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "appointment_attendance",
                table: "Appointments");

            migrationBuilder.DropColumn(
                name: "Attendance",
                table: "Appointments");
        }
    }
}
