using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class MessageTemplates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "MessageTemplates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(
                        type: "character varying(100)",
                        maxLength: 100,
                        nullable: false
                    ),
                    Channel = table.Column<string>(
                        type: "character varying(10)",
                        maxLength: 10,
                        nullable: false
                    ),
                    Subject = table.Column<string>(
                        type: "character varying(150)",
                        maxLength: 150,
                        nullable: true
                    ),
                    Body = table.Column<string>(
                        type: "character varying(5000)",
                        maxLength: 5000,
                        nullable: false
                    ),
                    Active = table.Column<bool>(type: "boolean", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    ClinicId = table.Column<Guid>(type: "uuid", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MessageTemplates", x => x.Id);
                    table.UniqueConstraint("AK_MessageTemplates_ClinicId_Id", x => new { x.ClinicId, x.Id });
                    table.CheckConstraint("message_template_channel", "\"Channel\" IN ('sms','email')");
                    table.ForeignKey(
                        name: "FK_MessageTemplates_Clinics_ClinicId",
                        column: x => x.ClinicId,
                        principalTable: "Clinics",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_MessageTemplates_ClinicId_Name",
                table: "MessageTemplates",
                columns: new[] { "ClinicId", "Name" }
            );

            // Same isolation as the other clinic-owned tables (TenantRowLevelSecurity).
            migrationBuilder.Sql(
                """
                ALTER TABLE "MessageTemplates" ENABLE ROW LEVEL SECURITY;
                CREATE POLICY tenant_isolation ON "MessageTemplates"
                  USING (gf_tenant_bypass() OR "ClinicId" IN (SELECT "ClinicId" FROM "ClinicOrganizations" WHERE "OrganizationId" = gf_tenant_organization()))
                  WITH CHECK (gf_tenant_bypass() OR "ClinicId" IN (SELECT "ClinicId" FROM "ClinicOrganizations" WHERE "OrganizationId" = gf_tenant_organization()));
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP POLICY tenant_isolation ON \"MessageTemplates\";");
            migrationBuilder.DropTable(name: "MessageTemplates");
        }
    }
}
