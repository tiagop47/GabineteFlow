using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Admin.Core.Migrations
{
    /// <summary>The SMS credits wallet and the recipient reservations belong to the communications module now
    /// (schema <c>communications</c>, same database, moved with their rows by the clinic migration
    /// CommunicationsSchema). Here the admin copies are dropped only once the module's copies exist, so no row is
    /// ever lost whichever migration runs first.</summary>
    public partial class CommunicationsLeaveAdmin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DO $$
                BEGIN
                  IF to_regclass('communications.communication_reservations') IS NOT NULL THEN
                    DROP TABLE IF EXISTS admin.communication_reservations;
                  END IF;
                  IF to_regclass('communications.sms_ledger') IS NOT NULL THEN
                    DROP TABLE IF EXISTS admin.sms_ledger;
                  END IF;
                  IF to_regclass('communications.sms_wallets') IS NOT NULL THEN
                    DROP TABLE IF EXISTS admin.sms_wallets;
                  END IF;
                END $$;
                """
            );
        }

        /// <inheritdoc />
        // The rows stay in schema communications; reverting CommunicationsSchema moves them back.
        protected override void Down(MigrationBuilder migrationBuilder) { }
    }
}
