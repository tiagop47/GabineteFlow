using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class OrganizationPatients : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DO $$ BEGIN
                  IF EXISTS (
                    SELECT 1 FROM (
                      SELECT "ClinicId" FROM "Patients" UNION SELECT "ClinicId" FROM "Appointments"
                      UNION SELECT "ClinicId" FROM "ClinicalRecords" UNION SELECT "ClinicId" FROM "CustomerReferences"
                      UNION SELECT "ClinicId" FROM "CashMovements"
                    ) used LEFT JOIN "ClinicOrganizations" o ON o."ClinicId" = used."ClinicId"
                    WHERE o."ClinicId" IS NULL
                  ) THEN RAISE EXCEPTION 'OrganizationPatients: missing ClinicOrganizations mapping; provision ownership explicitly before retrying.'; END IF;
                  IF EXISTS (
                    SELECT 1 FROM "Patients" p JOIN "ClinicOrganizations" o ON o."ClinicId" = p."ClinicId"
                    WHERE NULLIF(upper(regexp_replace(p."TaxNumber", '[[:space:]./-]', '', 'g')), '') IS NOT NULL
                    GROUP BY o."OrganizationId", upper(regexp_replace(p."TaxNumber", '[[:space:]./-]', '', 'g'))
                    HAVING count(*) > 1
                  ) THEN RAISE EXCEPTION 'OrganizationPatients: duplicate normalized tax numbers in an organization; review records without automatic merging.'; END IF;
                END $$;
                """
            );
            migrationBuilder.DropForeignKey(
                name: "FK_Appointments_Patients_ClinicId_PatientId",
                table: "Appointments"
            );

            migrationBuilder.DropForeignKey(
                name: "FK_ClinicalRecords_Patients_ClinicId_PatientId",
                table: "ClinicalRecords"
            );

            migrationBuilder.DropForeignKey(
                name: "FK_CustomerReferences_Patients_ClinicId_PatientId",
                table: "CustomerReferences"
            );

            migrationBuilder.DropForeignKey(name: "FK_Patients_Clinics_ClinicId", table: "Patients");

            migrationBuilder.DropUniqueConstraint(name: "AK_Patients_ClinicId_Id", table: "Patients");

            migrationBuilder.RenameColumn(name: "ClinicId", table: "Patients", newName: "OrganizationId");

            migrationBuilder.RenameIndex(
                name: "IX_Patients_ClinicId_Name",
                table: "Patients",
                newName: "IX_Patients_OrganizationId_Name"
            );

            migrationBuilder.AddColumn<Guid>(
                name: "OrganizationId",
                table: "CustomerReferences",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000")
            );

            migrationBuilder.AddColumn<Guid>(
                name: "OrganizationId",
                table: "ClinicalRecords",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000")
            );

            migrationBuilder.AddColumn<Guid>(
                name: "OrganizationId",
                table: "CashMovements",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000")
            );

            migrationBuilder.AddColumn<Guid>(
                name: "OrganizationId",
                table: "Appointments",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000")
            );

            migrationBuilder.Sql(
                """
                UPDATE "Patients" p SET "OrganizationId" = o."OrganizationId",
                  "TaxNumber" = NULLIF(upper(regexp_replace(p."TaxNumber", '[[:space:]./-]', '', 'g')), '')
                FROM "ClinicOrganizations" o WHERE o."ClinicId" = p."OrganizationId";
                UPDATE "Appointments" a SET "OrganizationId" = o."OrganizationId" FROM "ClinicOrganizations" o WHERE o."ClinicId" = a."ClinicId";
                UPDATE "ClinicalRecords" a SET "OrganizationId" = o."OrganizationId" FROM "ClinicOrganizations" o WHERE o."ClinicId" = a."ClinicId";
                UPDATE "CustomerReferences" a SET "OrganizationId" = o."OrganizationId" FROM "ClinicOrganizations" o WHERE o."ClinicId" = a."ClinicId";
                UPDATE "CashMovements" a SET "OrganizationId" = o."OrganizationId" FROM "ClinicOrganizations" o WHERE o."ClinicId" = a."ClinicId";
                ALTER TABLE "Appointments" ALTER COLUMN "OrganizationId" DROP DEFAULT;
                ALTER TABLE "ClinicalRecords" ALTER COLUMN "OrganizationId" DROP DEFAULT;
                ALTER TABLE "CustomerReferences" ALTER COLUMN "OrganizationId" DROP DEFAULT;
                ALTER TABLE "CashMovements" ALTER COLUMN "OrganizationId" DROP DEFAULT;
                ALTER TABLE "Appointments" DROP CONSTRAINT appointment_patient_overlap;
                ALTER TABLE "Appointments" ADD CONSTRAINT appointment_patient_overlap
                  EXCLUDE USING gist ("OrganizationId" WITH =, "PatientId" WITH =,
                    tstzrange("StartsAt", "EndsAt", '[)') WITH &&)
                  WHERE ("Status" IN ('Scheduled', 'Confirmed', 'Completed'));
                """
            );
            migrationBuilder.AddUniqueConstraint(
                name: "AK_Patients_OrganizationId_Id",
                table: "Patients",
                columns: new[] { "OrganizationId", "Id" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_Patients_OrganizationId_TaxNumber",
                table: "Patients",
                columns: new[] { "OrganizationId", "TaxNumber" },
                unique: true,
                filter: "\"TaxNumber\" IS NOT NULL"
            );

            migrationBuilder.AddCheckConstraint(
                name: "patient_tax_normalized",
                table: "Patients",
                sql: "\"TaxNumber\" IS NULL OR (\"TaxNumber\" <> '' AND \"TaxNumber\" = upper(regexp_replace(\"TaxNumber\", '[[:space:]./-]', '', 'g')))"
            );

            migrationBuilder.CreateIndex(
                name: "IX_CustomerReferences_OrganizationId_ClinicId",
                table: "CustomerReferences",
                columns: new[] { "OrganizationId", "ClinicId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_CustomerReferences_OrganizationId_PatientId",
                table: "CustomerReferences",
                columns: new[] { "OrganizationId", "PatientId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_ClinicalRecords_OrganizationId_ClinicId",
                table: "ClinicalRecords",
                columns: new[] { "OrganizationId", "ClinicId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_ClinicalRecords_OrganizationId_PatientId",
                table: "ClinicalRecords",
                columns: new[] { "OrganizationId", "PatientId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_CashMovements_OrganizationId_ClinicId",
                table: "CashMovements",
                columns: new[] { "OrganizationId", "ClinicId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_CashMovements_OrganizationId_PatientId",
                table: "CashMovements",
                columns: new[] { "OrganizationId", "PatientId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_Appointments_OrganizationId_ClinicId",
                table: "Appointments",
                columns: new[] { "OrganizationId", "ClinicId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_Appointments_OrganizationId_PatientId",
                table: "Appointments",
                columns: new[] { "OrganizationId", "PatientId" }
            );

            migrationBuilder.AddForeignKey(
                name: "FK_Appointments_ClinicOrganizations_OrganizationId_ClinicId",
                table: "Appointments",
                columns: new[] { "OrganizationId", "ClinicId" },
                principalTable: "ClinicOrganizations",
                principalColumns: new[] { "OrganizationId", "ClinicId" },
                onDelete: ReferentialAction.Restrict
            );

            migrationBuilder.AddForeignKey(
                name: "FK_Appointments_Patients_OrganizationId_PatientId",
                table: "Appointments",
                columns: new[] { "OrganizationId", "PatientId" },
                principalTable: "Patients",
                principalColumns: new[] { "OrganizationId", "Id" },
                onDelete: ReferentialAction.Restrict
            );

            migrationBuilder.AddForeignKey(
                name: "FK_CashMovements_ClinicOrganizations_OrganizationId_ClinicId",
                table: "CashMovements",
                columns: new[] { "OrganizationId", "ClinicId" },
                principalTable: "ClinicOrganizations",
                principalColumns: new[] { "OrganizationId", "ClinicId" },
                onDelete: ReferentialAction.Restrict
            );

            migrationBuilder.AddForeignKey(
                name: "FK_CashMovements_Patients_OrganizationId_PatientId",
                table: "CashMovements",
                columns: new[] { "OrganizationId", "PatientId" },
                principalTable: "Patients",
                principalColumns: new[] { "OrganizationId", "Id" },
                onDelete: ReferentialAction.Restrict
            );

            migrationBuilder.AddForeignKey(
                name: "FK_ClinicalRecords_ClinicOrganizations_OrganizationId_ClinicId",
                table: "ClinicalRecords",
                columns: new[] { "OrganizationId", "ClinicId" },
                principalTable: "ClinicOrganizations",
                principalColumns: new[] { "OrganizationId", "ClinicId" },
                onDelete: ReferentialAction.Restrict
            );

            migrationBuilder.AddForeignKey(
                name: "FK_ClinicalRecords_Patients_OrganizationId_PatientId",
                table: "ClinicalRecords",
                columns: new[] { "OrganizationId", "PatientId" },
                principalTable: "Patients",
                principalColumns: new[] { "OrganizationId", "Id" },
                onDelete: ReferentialAction.Restrict
            );

            migrationBuilder.AddForeignKey(
                name: "FK_CustomerReferences_ClinicOrganizations_OrganizationId_Clini~",
                table: "CustomerReferences",
                columns: new[] { "OrganizationId", "ClinicId" },
                principalTable: "ClinicOrganizations",
                principalColumns: new[] { "OrganizationId", "ClinicId" },
                onDelete: ReferentialAction.Restrict
            );

            migrationBuilder.AddForeignKey(
                name: "FK_CustomerReferences_Patients_OrganizationId_PatientId",
                table: "CustomerReferences",
                columns: new[] { "OrganizationId", "PatientId" },
                principalTable: "Patients",
                principalColumns: new[] { "OrganizationId", "Id" },
                onDelete: ReferentialAction.Restrict
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new NotSupportedException(
                "Organization-owned patients cannot be assigned back to one clinic automatically. Restore a reviewed backup instead."
            );
        }
    }
}
