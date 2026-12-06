using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class SigningUnlockFailuresPerRequest : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "FailedCount", table: "StaffPinCredentials");

            migrationBuilder.DropColumn(name: "LockedUntilUtc", table: "StaffPinCredentials");

            migrationBuilder.AddColumn<int>(
                name: "UnlockFailedCount",
                table: "SigningRequests",
                type: "integer",
                nullable: false,
                defaultValue: 0
            );

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "UnlockLockedUntilUtc",
                table: "SigningRequests",
                type: "timestamp with time zone",
                nullable: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "UnlockFailedCount", table: "SigningRequests");

            migrationBuilder.DropColumn(name: "UnlockLockedUntilUtc", table: "SigningRequests");

            migrationBuilder.AddColumn<int>(
                name: "FailedCount",
                table: "StaffPinCredentials",
                type: "integer",
                nullable: false,
                defaultValue: 0
            );

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LockedUntilUtc",
                table: "StaffPinCredentials",
                type: "timestamp with time zone",
                nullable: true
            );
        }
    }
}
