using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ReviewSecurityAndBooking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Version",
                table: "ClinicalRecords",
                type: "integer",
                nullable: false,
                defaultValue: 1
            );

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "OnlineRequestExpiresAt",
                table: "Appointments",
                type: "timestamp with time zone",
                nullable: true
            );

            migrationBuilder.CreateTable(
                name: "PublicBookingSubmissions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    RequestHash = table.Column<string>(
                        type: "character varying(64)",
                        maxLength: 64,
                        nullable: false
                    ),
                    ReceiptJson = table.Column<string>(
                        type: "character varying(2000)",
                        maxLength: 2000,
                        nullable: false
                    ),
                    CreatedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    ClinicId = table.Column<Guid>(type: "uuid", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PublicBookingSubmissions", x => x.Id);
                    table.UniqueConstraint(
                        "AK_PublicBookingSubmissions_ClinicId_Id",
                        x => new { x.ClinicId, x.Id }
                    );
                    table.ForeignKey(
                        name: "FK_PublicBookingSubmissions_Clinics_ClinicId",
                        column: x => x.ClinicId,
                        principalTable: "Clinics",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_PublicBookingSubmissions_ClinicId_Key",
                table: "PublicBookingSubmissions",
                columns: new[] { "ClinicId", "Key" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_PublicBookingSubmissions_CreatedAt",
                table: "PublicBookingSubmissions",
                column: "CreatedAt"
            );
            migrationBuilder.Sql(
                """
                UPDATE "Appointments" SET "OnlineRequestExpiresAt" = LEAST("StartsAt", CURRENT_TIMESTAMP + interval '24 hours')
                  WHERE "PendingApproval";
                ALTER TABLE "PublicBookingSubmissions" ENABLE ROW LEVEL SECURITY;
                CREATE POLICY tenant_isolation ON "PublicBookingSubmissions"
                  USING (gf_tenant_bypass() OR "ClinicId" IN (SELECT "ClinicId" FROM "ClinicOrganizations" WHERE "OrganizationId" = gf_tenant_organization()))
                  WITH CHECK (gf_tenant_bypass() OR "ClinicId" IN (SELECT "ClinicId" FROM "ClinicOrganizations" WHERE "OrganizationId" = gf_tenant_organization()));
                """
            );
            ReplaceOverlapConstraints(migrationBuilder, true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DO $$ BEGIN
                  IF EXISTS (SELECT 1 FROM "Appointments" WHERE "PendingApproval") THEN
                    RAISE EXCEPTION 'Approve or decline pending online requests before downgrading.';
                  END IF;
                END $$;
                """
            );
            ReplaceOverlapConstraints(migrationBuilder, false);
            migrationBuilder.DropTable(name: "PublicBookingSubmissions");

            migrationBuilder.DropColumn(name: "Version", table: "ClinicalRecords");

            migrationBuilder.DropColumn(name: "OnlineRequestExpiresAt", table: "Appointments");
        }

        private static void ReplaceOverlapConstraints(
            MigrationBuilder migrationBuilder,
            bool pendingDoesNotReserve
        )
        {
            var pending = pendingDoesNotReserve ? "NOT \"PendingApproval\" AND " : "";
            foreach (
                var (name, keys, extra) in new[]
                {
                    (
                        "appointment_practitioner_overlap",
                        "\"ClinicId\" WITH =, \"PractitionerId\" WITH =",
                        ""
                    ),
                    ("appointment_patient_overlap", "\"OrganizationId\" WITH =, \"PatientId\" WITH =", ""),
                    (
                        "appointment_staff_overlap",
                        "\"StaffOrganizationId\" WITH =, \"StaffMemberId\" WITH =",
                        "\"StaffMemberId\" IS NOT NULL AND "
                    ),
                }
            )
            {
                migrationBuilder.Sql(
                    $"""
                    ALTER TABLE "Appointments" DROP CONSTRAINT "{name}";
                    ALTER TABLE "Appointments" ADD CONSTRAINT "{name}"
                      EXCLUDE USING gist ({keys}, tstzrange("StartsAt", "EndsAt", '[)') WITH &&)
                      WHERE ({pending}{extra}"Status" IN ('Scheduled','Confirmed','Completed'));
                    """
                );
            }
        }
    }
}
