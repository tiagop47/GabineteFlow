using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class MachineOnlyScheduling : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "OccupiesPractitioner",
                table: "Services",
                type: "boolean",
                nullable: false,
                defaultValue: true
            );

            migrationBuilder.AddColumn<int>(
                name: "CleanupMinutes",
                table: "Equipment",
                type: "integer",
                nullable: false,
                defaultValue: 0
            );

            migrationBuilder.AddColumn<bool>(
                name: "BlocksPractitioner",
                table: "Appointments",
                type: "boolean",
                nullable: false,
                defaultValue: true
            );

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "EquipmentBusyUntilUtc",
                table: "Appointments",
                type: "timestamp with time zone",
                nullable: true
            );

            migrationBuilder.Sql(
                """
                UPDATE "Appointments"
                SET "EquipmentBusyUntilUtc" = "EndsAt"
                WHERE "EquipmentId" IS NOT NULL;
                """
            );

            migrationBuilder.AddCheckConstraint(
                name: "service_practitioner_or_equipment",
                table: "Services",
                sql: " \"OccupiesPractitioner\" OR \"EquipmentId\" IS NOT NULL "
            );

            migrationBuilder.AddCheckConstraint(
                name: "equipment_cleanup_minutes",
                table: "Equipment",
                sql: " \"CleanupMinutes\" BETWEEN 0 AND 60 "
            );

            migrationBuilder.AddCheckConstraint(
                name: "appointment_equipment_occupancy",
                table: "Appointments",
                sql: "(\"EquipmentId\" IS NULL AND \"EquipmentBusyUntilUtc\" IS NULL AND \"BlocksPractitioner\") OR (\"EquipmentId\" IS NOT NULL AND \"EquipmentBusyUntilUtc\" IS NOT NULL AND \"EquipmentBusyUntilUtc\" >= \"EndsAt\" AND \"EquipmentBusyUntilUtc\" <= \"EndsAt\" + interval '60 minutes')"
            );

            ReplaceOverlapConstraints(migrationBuilder, machineOnly: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            ReplaceOverlapConstraints(migrationBuilder, machineOnly: false);

            migrationBuilder.DropCheckConstraint(
                name: "service_practitioner_or_equipment",
                table: "Services"
            );

            migrationBuilder.DropCheckConstraint(name: "equipment_cleanup_minutes", table: "Equipment");

            migrationBuilder.DropCheckConstraint(
                name: "appointment_equipment_occupancy",
                table: "Appointments"
            );

            migrationBuilder.DropColumn(name: "OccupiesPractitioner", table: "Services");

            migrationBuilder.DropColumn(name: "CleanupMinutes", table: "Equipment");

            migrationBuilder.DropColumn(name: "BlocksPractitioner", table: "Appointments");

            migrationBuilder.DropColumn(name: "EquipmentBusyUntilUtc", table: "Appointments");
        }

        private static void ReplaceOverlapConstraints(MigrationBuilder migrationBuilder, bool machineOnly)
        {
            var practitionerFilter = machineOnly ? """ "BlocksPractitioner" AND """ : "";
            var machineEnd = machineOnly ? "EquipmentBusyUntilUtc" : "EndsAt";
            migrationBuilder.Sql(
                $"""
                ALTER TABLE "Appointments"
                    DROP CONSTRAINT "appointment_practitioner_overlap",
                    DROP CONSTRAINT "appointment_staff_overlap",
                    DROP CONSTRAINT "appointment_equipment_overlap";

                ALTER TABLE "Appointments"
                    ADD CONSTRAINT "appointment_practitioner_overlap"
                        EXCLUDE USING gist ("ClinicId" WITH =, "PractitionerId" WITH =,
                            tstzrange("StartsAt", "EndsAt", '[)') WITH &&)
                        WHERE (NOT "PendingApproval" AND {practitionerFilter} "Status" IN ('Scheduled','Confirmed','Completed')),
                    ADD CONSTRAINT "appointment_staff_overlap"
                        EXCLUDE USING gist ("StaffOrganizationId" WITH =, "StaffMemberId" WITH =,
                            tstzrange("StartsAt", "EndsAt", '[)') WITH &&)
                        WHERE (NOT "PendingApproval" AND "StaffMemberId" IS NOT NULL
                            AND {practitionerFilter} "Status" IN ('Scheduled','Confirmed','Completed')),
                    ADD CONSTRAINT "appointment_equipment_overlap"
                        EXCLUDE USING gist ("ClinicId" WITH =, "EquipmentId" WITH =,
                            tstzrange("StartsAt", "{machineEnd}", '[)') WITH &&)
                        WHERE (NOT "PendingApproval" AND "EquipmentId" IS NOT NULL AND "Status" IN ('Scheduled','Confirmed','Completed'));
                """
            );
        }
    }
}
