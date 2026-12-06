using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class SigningProofOrderAndCredentialLock : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "FailureWindowStartedAtUtc",
                table: "StaffPinCredentials",
                type: "timestamp with time zone",
                nullable: true
            );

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

            migrationBuilder.AddColumn<long>(
                name: "ProofSequence",
                table: "SignedDocuments",
                type: "bigint",
                nullable: false,
                defaultValue: 0L
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "FailureWindowStartedAtUtc", table: "StaffPinCredentials");

            migrationBuilder.DropColumn(name: "UnlockFailedCount", table: "SigningRequests");

            migrationBuilder.DropColumn(name: "UnlockLockedUntilUtc", table: "SigningRequests");

            migrationBuilder.DropColumn(name: "ProofSequence", table: "SignedDocuments");
        }
    }
}
