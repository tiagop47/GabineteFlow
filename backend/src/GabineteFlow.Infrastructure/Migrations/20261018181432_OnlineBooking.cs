using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class OnlineBooking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Origin",
                table: "Appointments",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Staff"
            );

            migrationBuilder.AddColumn<bool>(
                name: "PendingApproval",
                table: "Appointments",
                type: "boolean",
                nullable: false,
                defaultValue: false
            );

            migrationBuilder.CreateTable(
                name: "OnlineBookingSettings",
                columns: table => new
                {
                    ClinicId = table.Column<Guid>(type: "uuid", nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    Slug = table.Column<string>(
                        type: "character varying(60)",
                        maxLength: 60,
                        nullable: false
                    ),
                    MinNoticeHours = table.Column<int>(type: "integer", nullable: false),
                    MaxDaysAhead = table.Column<int>(type: "integer", nullable: false),
                    ServiceIds = table.Column<List<Guid>>(type: "uuid[]", nullable: false),
                    Intro = table.Column<string>(
                        type: "character varying(300)",
                        maxLength: 300,
                        nullable: true
                    ),
                    Version = table.Column<int>(type: "integer", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OnlineBookingSettings", x => x.ClinicId);
                    table.CheckConstraint(
                        "online_booking_notice",
                        "\"MinNoticeHours\" BETWEEN 0 AND 168 AND \"MaxDaysAhead\" BETWEEN 1 AND 180"
                    );
                    table.CheckConstraint(
                        "online_booking_slug",
                        "\"Slug\" ~ '^[a-z0-9][a-z0-9-]{1,58}[a-z0-9]$'"
                    );
                    table.ForeignKey(
                        name: "FK_OnlineBookingSettings_Clinics_ClinicId",
                        column: x => x.ClinicId,
                        principalTable: "Clinics",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_Appointments_PendingOnline",
                table: "Appointments",
                columns: new[] { "ClinicId", "StartsAt" },
                filter: "\"PendingApproval\""
            );

            migrationBuilder.AddCheckConstraint(
                name: "appointment_origin",
                table: "Appointments",
                sql: "\"Origin\" IN ('Staff','Online') AND (NOT \"PendingApproval\" OR \"Origin\" = 'Online')"
            );

            migrationBuilder.CreateIndex(
                name: "IX_OnlineBookingSettings_Slug",
                table: "OnlineBookingSettings",
                column: "Slug",
                unique: true
            );

            // Same isolation as the other clinic-owned tables (TenantRowLevelSecurity).
            migrationBuilder.Sql(
                """
                ALTER TABLE "OnlineBookingSettings" ENABLE ROW LEVEL SECURITY;
                CREATE POLICY tenant_isolation ON "OnlineBookingSettings"
                  USING (gf_tenant_bypass() OR "ClinicId" IN (SELECT "ClinicId" FROM "ClinicOrganizations" WHERE "OrganizationId" = gf_tenant_organization()))
                  WITH CHECK (gf_tenant_bypass() OR "ClinicId" IN (SELECT "ClinicId" FROM "ClinicOrganizations" WHERE "OrganizationId" = gf_tenant_organization()));
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP POLICY tenant_isolation ON \"OnlineBookingSettings\";");
            migrationBuilder.DropTable(name: "OnlineBookingSettings");

            migrationBuilder.DropIndex(name: "IX_Appointments_PendingOnline", table: "Appointments");

            migrationBuilder.DropCheckConstraint(name: "appointment_origin", table: "Appointments");

            migrationBuilder.DropColumn(name: "Origin", table: "Appointments");

            migrationBuilder.DropColumn(name: "PendingApproval", table: "Appointments");
        }
    }
}
