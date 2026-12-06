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

            // Existing proofs get the same per-patient order new signs use, so old proofs never tie.
            migrationBuilder.Sql(
                """
                UPDATE "SignedDocuments" AS d
                SET "ProofSequence" = ordered."Sequence"
                FROM (
                    SELECT "Id",
                        ROW_NUMBER() OVER (
                            PARTITION BY "OrganizationId", "PatientId"
                            ORDER BY "SignedAtUtc", "Id"
                        ) AS "Sequence"
                    FROM "SignedDocuments"
                ) AS ordered
                WHERE d."Id" = ordered."Id"
                """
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
