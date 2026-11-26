using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class RestoreCancelledPackSession : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "session_pack_ledger_kind",
                table: "SessionPackLedgerEntries"
            );

            migrationBuilder.CreateIndex(
                name: "IX_SessionPackLedgerEntries_RestoreAppointment",
                table: "SessionPackLedgerEntries",
                columns: new[] { "ClinicId", "AppointmentId" },
                unique: true,
                filter: "\"Kind\" = 'Restore' AND \"AppointmentId\" IS NOT NULL"
            );

            migrationBuilder.AddCheckConstraint(
                name: "session_pack_ledger_kind",
                table: "SessionPackLedgerEntries",
                sql: "\"Kind\" IN ('Purchase','Consume','Void','Adjust','Restore')"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SessionPackLedgerEntries_RestoreAppointment",
                table: "SessionPackLedgerEntries"
            );

            migrationBuilder.DropCheckConstraint(
                name: "session_pack_ledger_kind",
                table: "SessionPackLedgerEntries"
            );

            migrationBuilder.AddCheckConstraint(
                name: "session_pack_ledger_kind",
                table: "SessionPackLedgerEntries",
                sql: "\"Kind\" IN ('Purchase','Consume','Void','Adjust')"
            );
        }
    }
}
