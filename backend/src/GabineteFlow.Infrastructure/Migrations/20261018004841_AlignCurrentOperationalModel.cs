using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AlignCurrentOperationalModel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ClinicOrganizations",
                columns: table => new
                {
                    ClinicId = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClinicOrganizations", x => x.ClinicId);
                    table.UniqueConstraint(
                        "AK_ClinicOrganizations_OrganizationId_ClinicId",
                        x => new { x.OrganizationId, x.ClinicId }
                    );
                    table.ForeignKey(
                        name: "FK_ClinicOrganizations_Clinics_ClinicId",
                        column: x => x.ClinicId,
                        principalTable: "Clinics",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_PractitionerStaffLinks_OrganizationId_ClinicId",
                table: "PractitionerStaffLinks",
                columns: new[] { "OrganizationId", "ClinicId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_Appointments_StaffOrganizationId_ClinicId",
                table: "Appointments",
                columns: new[] { "StaffOrganizationId", "ClinicId" }
            );

            migrationBuilder.AddForeignKey(
                name: "FK_Appointments_ClinicOrganizations_StaffOrganizationId_Clinic~",
                table: "Appointments",
                columns: new[] { "StaffOrganizationId", "ClinicId" },
                principalTable: "ClinicOrganizations",
                principalColumns: new[] { "OrganizationId", "ClinicId" },
                onDelete: ReferentialAction.Restrict
            );

            migrationBuilder.AddForeignKey(
                name: "FK_PractitionerStaffLinks_ClinicOrganizations_OrganizationId_C~",
                table: "PractitionerStaffLinks",
                columns: new[] { "OrganizationId", "ClinicId" },
                principalTable: "ClinicOrganizations",
                principalColumns: new[] { "OrganizationId", "ClinicId" },
                onDelete: ReferentialAction.Restrict
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Appointments_ClinicOrganizations_StaffOrganizationId_Clinic~",
                table: "Appointments"
            );

            migrationBuilder.DropForeignKey(
                name: "FK_PractitionerStaffLinks_ClinicOrganizations_OrganizationId_C~",
                table: "PractitionerStaffLinks"
            );

            migrationBuilder.DropTable(name: "ClinicOrganizations");

            migrationBuilder.DropIndex(
                name: "IX_PractitionerStaffLinks_OrganizationId_ClinicId",
                table: "PractitionerStaffLinks"
            );

            migrationBuilder.DropIndex(
                name: "IX_Appointments_StaffOrganizationId_ClinicId",
                table: "Appointments"
            );
        }
    }
}
