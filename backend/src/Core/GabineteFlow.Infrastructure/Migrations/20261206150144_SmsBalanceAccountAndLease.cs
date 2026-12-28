using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class SmsBalanceAccountAndLease : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AccountRevision",
                schema: "communications",
                table: "sms_balance_readings",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true
            );

            migrationBuilder.AddColumn<Guid>(
                name: "AttemptId",
                schema: "communications",
                table: "sms_balance_readings",
                type: "uuid",
                nullable: true
            );

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "InFlightUntil",
                schema: "communications",
                table: "sms_balance_readings",
                type: "timestamp with time zone",
                nullable: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AccountRevision",
                schema: "communications",
                table: "sms_balance_readings"
            );

            migrationBuilder.DropColumn(
                name: "AttemptId",
                schema: "communications",
                table: "sms_balance_readings"
            );

            migrationBuilder.DropColumn(
                name: "InFlightUntil",
                schema: "communications",
                table: "sms_balance_readings"
            );
        }
    }
}
