using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CommunicationsSafeguards : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "provider_health",
                schema: "communications",
                columns: table => new
                {
                    Channel = table.Column<string>(
                        type: "character varying(5)",
                        maxLength: 5,
                        nullable: false
                    ),
                    ConsecutiveFailures = table.Column<int>(type: "integer", nullable: false),
                    OpenUntil = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    UpdatedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_provider_health", x => x.Channel);
                }
            );

            migrationBuilder.CreateTable(
                name: "send_quota_usage",
                schema: "communications",
                columns: table => new
                {
                    MessageId = table.Column<Guid>(type: "uuid", nullable: false),
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_send_quota_usage", x => x.MessageId);
                }
            );

            migrationBuilder.CreateTable(
                name: "send_quotas",
                schema: "communications",
                columns: table => new
                {
                    Scope = table.Column<Guid>(type: "uuid", nullable: false),
                    Channel = table.Column<string>(
                        type: "character varying(5)",
                        maxLength: 5,
                        nullable: false
                    ),
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                    Used = table.Column<int>(type: "integer", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey(
                        "PK_send_quotas",
                        x => new
                        {
                            x.Scope,
                            x.Channel,
                            x.Day,
                        }
                    );
                    table.CheckConstraint("send_quota_used", "\"Used\" >= 0");
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_send_quota_usage_Day",
                schema: "communications",
                table: "send_quota_usage",
                column: "Day"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "provider_health", schema: "communications");

            migrationBuilder.DropTable(name: "send_quota_usage", schema: "communications");

            migrationBuilder.DropTable(name: "send_quotas", schema: "communications");
        }
    }
}
