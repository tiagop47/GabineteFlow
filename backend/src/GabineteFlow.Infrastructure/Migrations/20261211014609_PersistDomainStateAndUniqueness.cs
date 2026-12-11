using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PersistDomainStateAndUniqueness : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                LOCK TABLE "CustomerReferences", "SignedDocuments" IN SHARE MODE;

                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM "SignedDocuments"
                        GROUP BY "OrganizationId", "PatientId", "ProofSequence"
                        HAVING count(*) > 1
                    ) THEN
                        RAISE EXCEPTION 'Cannot add signing proof index: duplicate ProofSequence per organization and patient in SignedDocuments.'
                            USING ERRCODE = '23505';
                    END IF;

                    IF EXISTS (
                        SELECT 1 FROM "CustomerReferences"
                        GROUP BY "ClinicId", "ConnectionId", lower("CustomerKey")
                        HAVING count(*) > 1
                    ) THEN
                        RAISE EXCEPTION 'Cannot add XD customer key index: case-insensitive CustomerKey collision per clinic and connection in CustomerReferences.'
                            USING ERRCODE = '23505';
                    END IF;
                END $$;
                """
            );

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "RemovedAtUtc",
                table: "StaffMembers",
                type: "timestamp with time zone",
                nullable: true
            );

            migrationBuilder.AddColumn<bool>(
                name: "CreatedOnline",
                table: "Patients",
                type: "boolean",
                nullable: false,
                defaultValue: false
            );

            migrationBuilder.Sql(
                """
                UPDATE "StaffMembers" AS staff
                SET "RemovedAtUtc" = removal."RemovedAtUtc"
                FROM (
                    SELECT mapping."OrganizationId", entry."ResourceId", min(entry."At") AS "RemovedAtUtc"
                    FROM "AuditEntries" AS entry
                    JOIN "ClinicOrganizations" AS mapping ON mapping."ClinicId" = entry."ClinicId"
                    WHERE entry."Action" = 'Team.MemberDeleted'
                    GROUP BY mapping."OrganizationId", entry."ResourceId"
                ) AS removal
                WHERE staff."OrganizationId" = removal."OrganizationId" AND staff."Id" = removal."ResourceId";

                UPDATE "Patients" AS patient
                SET "CreatedOnline" = true
                FROM "AuditEntries" AS entry
                JOIN "ClinicOrganizations" AS mapping ON mapping."ClinicId" = entry."ClinicId"
                WHERE entry."Action" = 'Patient.CreatedOnline'
                    AND patient."OrganizationId" = mapping."OrganizationId"
                    AND patient."Id" = entry."ResourceId";
                """
            );

            migrationBuilder.CreateIndex(
                name: "IX_SignedDocuments_OrganizationId_PatientId_ProofSequence",
                table: "SignedDocuments",
                columns: new[] { "OrganizationId", "PatientId", "ProofSequence" },
                unique: true
            );

            migrationBuilder.Sql(
                """
                CREATE UNIQUE INDEX "IX_CustomerReferences_ClinicId_ConnectionId_CustomerKeyLower"
                    ON "CustomerReferences" ("ClinicId", "ConnectionId", lower("CustomerKey"));
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DROP INDEX "IX_CustomerReferences_ClinicId_ConnectionId_CustomerKeyLower";
                """
            );

            migrationBuilder.DropIndex(
                name: "IX_SignedDocuments_OrganizationId_PatientId_ProofSequence",
                table: "SignedDocuments"
            );

            migrationBuilder.DropColumn(name: "RemovedAtUtc", table: "StaffMembers");

            migrationBuilder.DropColumn(name: "CreatedOnline", table: "Patients");
        }
    }
}
