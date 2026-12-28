using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class SmsBalanceHealth : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "FailedAt",
                schema: "communications",
                table: "outbox_messages",
                type: "timestamp with time zone",
                nullable: true
            );

            migrationBuilder.CreateTable(
                name: "sms_balance_readings",
                schema: "communications",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Credits = table.Column<int>(type: "integer", nullable: true),
                    ReadAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CheckedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    LastError = table.Column<string>(
                        type: "character varying(200)",
                        maxLength: 200,
                        nullable: true
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sms_balance_readings", x => x.OrganizationId);
                }
            );

            migrationBuilder.Sql(
                """
                ALTER TABLE communications.sms_balance_readings ENABLE ROW LEVEL SECURITY;
                ALTER TABLE communications.sms_balance_readings FORCE ROW LEVEL SECURITY;
                CREATE POLICY tenant_isolation ON communications.sms_balance_readings
                USING (gf_tenant_bypass() OR "OrganizationId" = gf_tenant_organization())
                WITH CHECK (gf_tenant_bypass() OR "OrganizationId" = gf_tenant_organization());
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "sms_balance_readings", schema: "communications");

            migrationBuilder.DropColumn(name: "FailedAt", schema: "communications", table: "outbox_messages");
        }
    }
}
