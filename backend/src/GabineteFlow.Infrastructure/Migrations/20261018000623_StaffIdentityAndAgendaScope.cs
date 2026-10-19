using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class StaffIdentityAndAgendaScope : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "StaffMemberId",
                table: "Appointments",
                type: "uuid",
                nullable: true
            );

            migrationBuilder.AddColumn<Guid>(
                name: "StaffOrganizationId",
                table: "Appointments",
                type: "uuid",
                nullable: true
            );

            migrationBuilder.CreateTable(
                name: "StaffMembers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<string>(
                        type: "character varying(450)",
                        maxLength: 450,
                        nullable: false
                    ),
                    Name = table.Column<string>(
                        type: "character varying(100)",
                        maxLength: 100,
                        nullable: false
                    ),
                    Active = table.Column<bool>(type: "boolean", nullable: false),
                    TransferBufferMinutes = table.Column<int>(type: "integer", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StaffMembers", x => x.Id);
                    table.UniqueConstraint(
                        "AK_StaffMembers_OrganizationId_Id",
                        x => new { x.OrganizationId, x.Id }
                    );
                    table.CheckConstraint(
                        "staff_transfer_buffer",
                        "\"TransferBufferMinutes\" BETWEEN 0 AND 180"
                    );
                    table.ForeignKey(
                        name: "FK_StaffMembers_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "PractitionerStaffLinks",
                columns: table => new
                {
                    ClinicId = table.Column<Guid>(type: "uuid", nullable: false),
                    PractitionerId = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    StaffMemberId = table.Column<Guid>(type: "uuid", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PractitionerStaffLinks", x => new { x.ClinicId, x.PractitionerId });
                    table.ForeignKey(
                        name: "FK_PractitionerStaffLinks_Practitioners_ClinicId_PractitionerId",
                        columns: x => new { x.ClinicId, x.PractitionerId },
                        principalTable: "Practitioners",
                        principalColumns: new[] { "ClinicId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_PractitionerStaffLinks_StaffMembers_OrganizationId_StaffMem~",
                        columns: x => new { x.OrganizationId, x.StaffMemberId },
                        principalTable: "StaffMembers",
                        principalColumns: new[] { "OrganizationId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_Appointments_StaffOrganizationId_StaffMemberId_StartsAt",
                table: "Appointments",
                columns: new[] { "StaffOrganizationId", "StaffMemberId", "StartsAt" }
            );

            migrationBuilder.AddCheckConstraint(
                name: "appointment_staff_pair",
                table: "Appointments",
                sql: "(\"StaffOrganizationId\" IS NULL) = (\"StaffMemberId\" IS NULL)"
            );

            migrationBuilder.CreateIndex(
                name: "IX_PractitionerStaffLinks_ClinicId_StaffMemberId",
                table: "PractitionerStaffLinks",
                columns: new[] { "ClinicId", "StaffMemberId" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_PractitionerStaffLinks_OrganizationId_StaffMemberId",
                table: "PractitionerStaffLinks",
                columns: new[] { "OrganizationId", "StaffMemberId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_StaffMembers_OrganizationId_UserId",
                table: "StaffMembers",
                columns: new[] { "OrganizationId", "UserId" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_StaffMembers_UserId_Active",
                table: "StaffMembers",
                columns: new[] { "UserId", "Active" }
            );

            migrationBuilder.AddForeignKey(
                name: "FK_Appointments_StaffMembers_StaffOrganizationId_StaffMemberId",
                table: "Appointments",
                columns: new[] { "StaffOrganizationId", "StaffMemberId" },
                principalTable: "StaffMembers",
                principalColumns: new[] { "OrganizationId", "Id" },
                onDelete: ReferentialAction.Restrict
            );
            migrationBuilder.Sql(
                """
                ALTER TABLE "Appointments" ADD CONSTRAINT "appointment_staff_overlap"
                EXCLUDE USING gist ("StaffOrganizationId" WITH =, "StaffMemberId" WITH =,
                    tstzrange("StartsAt", "EndsAt", '[)') WITH &&)
                WHERE ("StaffMemberId" IS NOT NULL AND "Status" IN ('Scheduled', 'Confirmed', 'Completed'));
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "ALTER TABLE \"Appointments\" DROP CONSTRAINT \"appointment_staff_overlap\";"
            );
            migrationBuilder.DropForeignKey(
                name: "FK_Appointments_StaffMembers_StaffOrganizationId_StaffMemberId",
                table: "Appointments"
            );

            migrationBuilder.DropTable(name: "PractitionerStaffLinks");

            migrationBuilder.DropTable(name: "StaffMembers");

            migrationBuilder.DropIndex(
                name: "IX_Appointments_StaffOrganizationId_StaffMemberId_StartsAt",
                table: "Appointments"
            );

            migrationBuilder.DropCheckConstraint(name: "appointment_staff_pair", table: "Appointments");

            migrationBuilder.DropColumn(name: "StaffMemberId", table: "Appointments");

            migrationBuilder.DropColumn(name: "StaffOrganizationId", table: "Appointments");
        }
    }
}
