using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class SigningTabletExit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "TabletExitedAtUtc",
                table: "SigningRequests",
                type: "timestamp with time zone",
                nullable: true
            );

            // Requests whose tablet already exited keep that state: the exit was only recorded in
            // the audit log, so copy the earliest exit event onto the request. Cancelled requests
            // without an exit event stay locked, exactly as before.
            migrationBuilder.Sql(
                """
                UPDATE "SigningRequests" AS r
                SET "TabletExitedAtUtc" = exits."ExitedAtUtc"
                FROM (
                    SELECT a."ClinicId", a."ResourceId" AS "RequestId", MIN(a."At") AS "ExitedAtUtc"
                    FROM "AuditEntries" AS a
                    WHERE a."Action" IN ('SigningSession.Unlocked', 'SigningSession.Abandoned')
                    GROUP BY a."ClinicId", a."ResourceId"
                ) AS exits
                WHERE r."ClinicId" = exits."ClinicId"
                  AND r."Id" = exits."RequestId"
                  AND r."TabletExitedAtUtc" IS NULL
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "TabletExitedAtUtc", table: "SigningRequests");
        }
    }
}
