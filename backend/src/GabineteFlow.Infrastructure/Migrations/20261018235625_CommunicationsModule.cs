using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CommunicationsModule : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CommunicationPreferencesUpdatedAt",
                table: "Patients",
                type: "timestamp with time zone",
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "CommunicationPreferencesUpdatedBy",
                table: "Patients",
                type: "character varying(450)",
                maxLength: 450,
                nullable: true
            );

            migrationBuilder.AddColumn<bool>(
                name: "PromotionalEmailConsent",
                table: "Patients",
                type: "boolean",
                nullable: false,
                defaultValue: false
            );

            migrationBuilder.AddColumn<bool>(
                name: "PromotionalSmsConsent",
                table: "Patients",
                type: "boolean",
                nullable: false,
                defaultValue: false
            );

            migrationBuilder.AddColumn<bool>(
                name: "TransactionalEmailAllowed",
                table: "Patients",
                type: "boolean",
                nullable: false,
                defaultValue: false
            );

            migrationBuilder.AddColumn<bool>(
                name: "TransactionalSmsAllowed",
                table: "Patients",
                type: "boolean",
                nullable: false,
                defaultValue: false
            );

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "AcceptedAt",
                table: "outbox_messages",
                type: "timestamp with time zone",
                nullable: true
            );

            migrationBuilder.AddColumn<Guid>(
                name: "AppointmentId",
                table: "outbox_messages",
                type: "uuid",
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "Purpose",
                table: "outbox_messages",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "transactional"
            );

            migrationBuilder.AddColumn<int>(
                name: "Segments",
                table: "outbox_messages",
                type: "integer",
                nullable: false,
                defaultValue: 0
            );

            migrationBuilder.AddColumn<Guid>(
                name: "TemplateId",
                table: "outbox_messages",
                type: "uuid",
                nullable: true
            );

            migrationBuilder.CreateTable(
                name: "CommunicationSettings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SmsEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    EmailEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    SmsSender = table.Column<string>(
                        type: "character varying(16)",
                        maxLength: 16,
                        nullable: true
                    ),
                    ConfirmationTemplateId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReminderTemplateId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReminderHoursBefore = table.Column<int>(type: "integer", nullable: false),
                    RescheduleTemplateId = table.Column<Guid>(type: "uuid", nullable: true),
                    CancellationTemplateId = table.Column<Guid>(type: "uuid", nullable: true),
                    QuietHoursStart = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    QuietHoursEnd = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    ClinicId = table.Column<Guid>(type: "uuid", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CommunicationSettings", x => x.Id);
                    table.UniqueConstraint(
                        "AK_CommunicationSettings_ClinicId_Id",
                        x => new { x.ClinicId, x.Id }
                    );
                    table.CheckConstraint(
                        "communication_reminder_hours",
                        "\"ReminderHoursBefore\" BETWEEN 1 AND 72"
                    );
                    table.ForeignKey(
                        name: "FK_CommunicationSettings_Clinics_ClinicId",
                        column: x => x.ClinicId,
                        principalTable: "Clinics",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_outbox_messages_AppointmentId_Status",
                table: "outbox_messages",
                columns: new[] { "AppointmentId", "Status" },
                filter: "\"AppointmentId\" IS NOT NULL"
            );

            migrationBuilder.AddCheckConstraint(
                name: "outbox_purpose",
                table: "outbox_messages",
                sql: "\"Purpose\" IN ('transactional','promotional')"
            );

            migrationBuilder.CreateIndex(
                name: "IX_CommunicationSettings_ClinicId",
                table: "CommunicationSettings",
                column: "ClinicId",
                unique: true
            );

            // Same isolation as the other clinic-owned tables (TenantRowLevelSecurity).
            migrationBuilder.Sql(
                """
                ALTER TABLE "CommunicationSettings" ENABLE ROW LEVEL SECURITY;
                CREATE POLICY tenant_isolation ON "CommunicationSettings"
                  USING (gf_tenant_bypass() OR "ClinicId" IN (SELECT "ClinicId" FROM "ClinicOrganizations" WHERE "OrganizationId" = gf_tenant_organization()))
                  WITH CHECK (gf_tenant_bypass() OR "ClinicId" IN (SELECT "ClinicId" FROM "ClinicOrganizations" WHERE "OrganizationId" = gf_tenant_organization()));
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP POLICY tenant_isolation ON \"CommunicationSettings\";");
            migrationBuilder.DropTable(name: "CommunicationSettings");

            migrationBuilder.DropIndex(
                name: "IX_outbox_messages_AppointmentId_Status",
                table: "outbox_messages"
            );

            migrationBuilder.DropCheckConstraint(name: "outbox_purpose", table: "outbox_messages");

            migrationBuilder.DropColumn(name: "CommunicationPreferencesUpdatedAt", table: "Patients");

            migrationBuilder.DropColumn(name: "CommunicationPreferencesUpdatedBy", table: "Patients");

            migrationBuilder.DropColumn(name: "PromotionalEmailConsent", table: "Patients");

            migrationBuilder.DropColumn(name: "PromotionalSmsConsent", table: "Patients");

            migrationBuilder.DropColumn(name: "TransactionalEmailAllowed", table: "Patients");

            migrationBuilder.DropColumn(name: "TransactionalSmsAllowed", table: "Patients");

            migrationBuilder.DropColumn(name: "AcceptedAt", table: "outbox_messages");

            migrationBuilder.DropColumn(name: "AppointmentId", table: "outbox_messages");

            migrationBuilder.DropColumn(name: "Purpose", table: "outbox_messages");

            migrationBuilder.DropColumn(name: "Segments", table: "outbox_messages");

            migrationBuilder.DropColumn(name: "TemplateId", table: "outbox_messages");
        }
    }
}
