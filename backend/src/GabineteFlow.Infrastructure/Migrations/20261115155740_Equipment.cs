using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Equipment : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "EquipmentId",
                table: "Services",
                type: "uuid",
                nullable: true
            );

            migrationBuilder.AddColumn<Guid>(
                name: "EquipmentId",
                table: "Appointments",
                type: "uuid",
                nullable: true
            );

            migrationBuilder.CreateTable(
                name: "Equipment",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(
                        type: "character varying(100)",
                        maxLength: 100,
                        nullable: false
                    ),
                    Active = table.Column<bool>(type: "boolean", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    ClinicId = table.Column<Guid>(type: "uuid", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Equipment", x => x.Id);
                    table.UniqueConstraint("AK_Equipment_ClinicId_Id", x => new { x.ClinicId, x.Id });
                    table.ForeignKey(
                        name: "FK_Equipment_Clinics_ClinicId",
                        column: x => x.ClinicId,
                        principalTable: "Clinics",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_Services_ClinicId_EquipmentId",
                table: "Services",
                columns: new[] { "ClinicId", "EquipmentId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_Appointments_ClinicId_EquipmentId",
                table: "Appointments",
                columns: new[] { "ClinicId", "EquipmentId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_Equipment_ClinicId_Name",
                table: "Equipment",
                columns: new[] { "ClinicId", "Name" },
                unique: true
            );

            migrationBuilder.AddForeignKey(
                name: "FK_Appointments_Equipment_ClinicId_EquipmentId",
                table: "Appointments",
                columns: new[] { "ClinicId", "EquipmentId" },
                principalTable: "Equipment",
                principalColumns: new[] { "ClinicId", "Id" },
                onDelete: ReferentialAction.Restrict
            );

            migrationBuilder.AddForeignKey(
                name: "FK_Services_Equipment_ClinicId_EquipmentId",
                table: "Services",
                columns: new[] { "ClinicId", "EquipmentId" },
                principalTable: "Equipment",
                principalColumns: new[] { "ClinicId", "Id" },
                onDelete: ReferentialAction.Restrict
            );

            // Final guarantee against double booking of a machine, same filter as the practitioner/patient
            // constraints: pending online requests and cancelled/no-show bookings do not occupy it.
            migrationBuilder.Sql(
                """
                ALTER TABLE "Appointments" ADD CONSTRAINT "appointment_equipment_overlap"
                  EXCLUDE USING gist ("ClinicId" WITH =, "EquipmentId" WITH =, tstzrange("StartsAt", "EndsAt", '[)') WITH &&)
                  WHERE (NOT "PendingApproval" AND "EquipmentId" IS NOT NULL AND "Status" IN ('Scheduled','Confirmed','Completed'));
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """ALTER TABLE "Appointments" DROP CONSTRAINT "appointment_equipment_overlap";"""
            );

            migrationBuilder.DropForeignKey(
                name: "FK_Appointments_Equipment_ClinicId_EquipmentId",
                table: "Appointments"
            );

            migrationBuilder.DropForeignKey(
                name: "FK_Services_Equipment_ClinicId_EquipmentId",
                table: "Services"
            );

            migrationBuilder.DropTable(name: "Equipment");

            migrationBuilder.DropIndex(name: "IX_Services_ClinicId_EquipmentId", table: "Services");

            migrationBuilder.DropIndex(name: "IX_Appointments_ClinicId_EquipmentId", table: "Appointments");

            migrationBuilder.DropColumn(name: "EquipmentId", table: "Services");

            migrationBuilder.DropColumn(name: "EquipmentId", table: "Appointments");
        }
    }
}
