using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AppointmentPaymentRecorded : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "PaymentRecorded",
                table: "Appointments",
                type: "boolean",
                nullable: false,
                defaultValue: false
            );
            // Preserve every legacy movement, including duplicates, and prevent any new receipt for an already paid appointment.
            migrationBuilder.Sql(
                """
                UPDATE "Appointments" AS appointment SET "PaymentRecorded" = TRUE
                WHERE EXISTS (SELECT 1 FROM "CashMovements" AS movement
                  WHERE movement."ClinicId" = appointment."ClinicId" AND movement."AppointmentId" = appointment."Id"
                    AND movement."Type" = 'Income');
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "PaymentRecorded", table: "Appointments");
        }
    }
}
