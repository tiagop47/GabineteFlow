using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAppointmentPreIntake : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "PreIntakeEnabled",
                table: "OnlineBookingSettings",
                type: "boolean",
                nullable: false,
                defaultValue: false
            );

            migrationBuilder.CreateTable(
                name: "AppointmentPreIntakes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ClinicId = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    AppointmentId = table.Column<Guid>(type: "uuid", nullable: false),
                    PatientId = table.Column<Guid>(type: "uuid", nullable: false),
                    PortalRequestOwnerId = table.Column<string>(
                        type: "character varying(450)",
                        maxLength: 450,
                        nullable: true
                    ),
                    Status = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: false
                    ),
                    MainReason = table.Column<string>(
                        type: "character varying(1000)",
                        maxLength: 1000,
                        nullable: true
                    ),
                    AllergiesOrContraindications = table.Column<string>(
                        type: "character varying(1000)",
                        maxLength: 1000,
                        nullable: true
                    ),
                    CurrentMedicationOrConditions = table.Column<string>(
                        type: "character varying(1000)",
                        maxLength: 1000,
                        nullable: true
                    ),
                    AdditionalNotes = table.Column<string>(
                        type: "character varying(1500)",
                        maxLength: 1500,
                        nullable: true
                    ),
                    ConsentAcceptedAtUtc = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    ConsentVersion = table.Column<string>(
                        type: "character varying(32)",
                        maxLength: 32,
                        nullable: true
                    ),
                    ConsentRevokedAtUtc = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    SubmittedAtUtc = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    Version = table.Column<int>(type: "integer", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppointmentPreIntakes", x => new { x.ClinicId, x.Id });
                    table.CheckConstraint(
                        "pre_intake_state",
                        "(\"Status\" = 'Submitted' AND \"MainReason\" IS NOT NULL AND \"ConsentAcceptedAtUtc\" IS NOT NULL AND \"ConsentVersion\" IS NOT NULL) OR (\"Status\" IN ('Revoked','Anonymized','Purged') AND \"MainReason\" IS NULL AND \"AllergiesOrContraindications\" IS NULL AND \"CurrentMedicationOrConditions\" IS NULL AND \"AdditionalNotes\" IS NULL)"
                    );
                    table.ForeignKey(
                        name: "FK_AppointmentPreIntakes_Appointments_ClinicId_AppointmentId",
                        columns: x => new { x.ClinicId, x.AppointmentId },
                        principalTable: "Appointments",
                        principalColumns: new[] { "ClinicId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_AppointmentPreIntakes_Clinics_ClinicId",
                        column: x => x.ClinicId,
                        principalTable: "Clinics",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_AppointmentPreIntakes_Patients_OrganizationId_PatientId",
                        columns: x => new { x.OrganizationId, x.PatientId },
                        principalTable: "Patients",
                        principalColumns: new[] { "OrganizationId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_AppointmentPreIntakes_ClinicId_AppointmentId",
                table: "AppointmentPreIntakes",
                columns: new[] { "ClinicId", "AppointmentId" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_AppointmentPreIntakes_ClinicId_PortalRequestOwnerId",
                table: "AppointmentPreIntakes",
                columns: new[] { "ClinicId", "PortalRequestOwnerId" },
                filter: "\"PortalRequestOwnerId\" IS NOT NULL"
            );

            migrationBuilder.CreateIndex(
                name: "IX_AppointmentPreIntakes_OrganizationId_PatientId",
                table: "AppointmentPreIntakes",
                columns: new[] { "OrganizationId", "PatientId" }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "AppointmentPreIntakes");

            migrationBuilder.DropColumn(name: "PreIntakeEnabled", table: "OnlineBookingSettings");
        }
    }
}
