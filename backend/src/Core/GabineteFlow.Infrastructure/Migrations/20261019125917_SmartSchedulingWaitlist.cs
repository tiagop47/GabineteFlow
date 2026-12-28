using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class SmartSchedulingWaitlist : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "WaitlistEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    PatientId = table.Column<Guid>(type: "uuid", nullable: false),
                    ServiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    PreferredPractitionerId = table.Column<Guid>(type: "uuid", nullable: true),
                    EarliestStart = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    LatestEnd = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    RequestedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    Status = table.Column<string>(
                        type: "character varying(12)",
                        maxLength: 12,
                        nullable: false
                    ),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    AppointmentId = table.Column<Guid>(type: "uuid", nullable: true),
                    ClinicId = table.Column<Guid>(type: "uuid", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WaitlistEntries", x => x.Id);
                    table.CheckConstraint(
                        "waitlist_state",
                        "(\"Status\" IN ('Waiting','Cancelled') AND \"AppointmentId\" IS NULL) OR (\"Status\" = 'Booked' AND \"AppointmentId\" IS NOT NULL)"
                    );
                    table.CheckConstraint("waitlist_window", "\"LatestEnd\" > \"EarliestStart\"");
                    table.ForeignKey(
                        name: "FK_WaitlistEntries_Appointments_AppointmentId",
                        column: x => x.AppointmentId,
                        principalTable: "Appointments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_WaitlistEntries_Clinics_ClinicId",
                        column: x => x.ClinicId,
                        principalTable: "Clinics",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_WaitlistEntries_Patients_OrganizationId_PatientId",
                        columns: x => new { x.OrganizationId, x.PatientId },
                        principalTable: "Patients",
                        principalColumns: new[] { "OrganizationId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_WaitlistEntries_Practitioners_ClinicId_PreferredPractitione~",
                        columns: x => new { x.ClinicId, x.PreferredPractitionerId },
                        principalTable: "Practitioners",
                        principalColumns: new[] { "ClinicId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_WaitlistEntries_Services_ClinicId_ServiceId",
                        columns: x => new { x.ClinicId, x.ServiceId },
                        principalTable: "Services",
                        principalColumns: new[] { "ClinicId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_WaitlistEntries_AppointmentId",
                table: "WaitlistEntries",
                column: "AppointmentId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_WaitlistEntries_ClinicId_PatientId_ServiceId",
                table: "WaitlistEntries",
                columns: new[] { "ClinicId", "PatientId", "ServiceId" },
                unique: true,
                filter: "\"Status\" = 'Waiting'"
            );

            migrationBuilder.CreateIndex(
                name: "IX_WaitlistEntries_ClinicId_PreferredPractitionerId",
                table: "WaitlistEntries",
                columns: new[] { "ClinicId", "PreferredPractitionerId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_WaitlistEntries_ClinicId_ServiceId",
                table: "WaitlistEntries",
                columns: new[] { "ClinicId", "ServiceId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_WaitlistEntries_ClinicId_Status_RequestedAt",
                table: "WaitlistEntries",
                columns: new[] { "ClinicId", "Status", "RequestedAt" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_WaitlistEntries_OrganizationId_PatientId",
                table: "WaitlistEntries",
                columns: new[] { "OrganizationId", "PatientId" }
            );
            migrationBuilder.Sql(
                """
                ALTER TABLE "WaitlistEntries" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "WaitlistEntries" FORCE ROW LEVEL SECURITY;
                CREATE POLICY tenant_isolation ON "WaitlistEntries"
                USING (gf_tenant_bypass() OR "OrganizationId" = gf_tenant_organization())
                WITH CHECK (gf_tenant_bypass() OR "OrganizationId" = gf_tenant_organization());
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "WaitlistEntries");
        }
    }
}
