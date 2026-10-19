using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Admin.Core.Migrations
{
    /// <inheritdoc />
    public partial class InitialAdminSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(name: "admin");

            migrationBuilder.CreateTable(
                name: "commercial_audit_entries",
                schema: "admin",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ActorId = table.Column<string>(
                        type: "character varying(100)",
                        maxLength: 100,
                        nullable: false
                    ),
                    Action = table.Column<string>(
                        type: "character varying(100)",
                        maxLength: 100,
                        nullable: false
                    ),
                    TargetType = table.Column<string>(
                        type: "character varying(50)",
                        maxLength: 50,
                        nullable: false
                    ),
                    TargetId = table.Column<Guid>(type: "uuid", nullable: false),
                    Details = table.Column<string>(
                        type: "character varying(2000)",
                        maxLength: 2000,
                        nullable: true
                    ),
                    CreatedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_commercial_audit_entries", x => x.Id);
                }
            );

            migrationBuilder.CreateTable(
                name: "establishment_integrations",
                schema: "admin",
                columns: table => new
                {
                    EstablishmentId = table.Column<Guid>(type: "uuid", nullable: false),
                    IntegrationConnectionId = table.Column<Guid>(type: "uuid", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey(
                        "PK_establishment_integrations",
                        x => new { x.EstablishmentId, x.IntegrationConnectionId }
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "integration_connections",
                schema: "admin",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(
                        type: "character varying(100)",
                        maxLength: 100,
                        nullable: false
                    ),
                    Provider = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: false
                    ),
                    EncryptedConfiguration = table.Column<string>(
                        type: "character varying(4000)",
                        maxLength: 4000,
                        nullable: false
                    ),
                    Status = table.Column<string>(
                        type: "character varying(30)",
                        maxLength: 30,
                        nullable: false
                    ),
                    LastTestedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    LastError = table.Column<string>(
                        type: "character varying(1000)",
                        maxLength: 1000,
                        nullable: true
                    ),
                    CreatedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_integration_connections", x => x.Id);
                }
            );

            migrationBuilder.CreateTable(
                name: "organizations",
                schema: "admin",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    LegalName = table.Column<string>(
                        type: "character varying(150)",
                        maxLength: 150,
                        nullable: false
                    ),
                    TradeName = table.Column<string>(
                        type: "character varying(150)",
                        maxLength: 150,
                        nullable: true
                    ),
                    VatNumber = table.Column<string>(
                        type: "character varying(30)",
                        maxLength: 30,
                        nullable: true
                    ),
                    Status = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: false
                    ),
                    CreatedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_organizations", x => x.Id);
                }
            );

            migrationBuilder.CreateTable(
                name: "establishments",
                schema: "admin",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(
                        type: "character varying(100)",
                        maxLength: 100,
                        nullable: false
                    ),
                    TimeZone = table.Column<string>(
                        type: "character varying(80)",
                        maxLength: 80,
                        nullable: false
                    ),
                    Active = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_establishments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_establishments_organizations_OrganizationId",
                        column: x => x.OrganizationId,
                        principalSchema: "admin",
                        principalTable: "organizations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "subscriptions",
                schema: "admin",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: false
                    ),
                    StartsAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    CurrentPeriodEnd = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    MaxActiveUsers = table.Column<int>(type: "integer", nullable: false),
                    GracePeriodDays = table.Column<int>(type: "integer", nullable: false),
                    SuspendedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    SuspensionReason = table.Column<string>(
                        type: "character varying(250)",
                        maxLength: 250,
                        nullable: true
                    ),
                    CancelledAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_subscriptions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_subscriptions_organizations_OrganizationId",
                        column: x => x.OrganizationId,
                        principalSchema: "admin",
                        principalTable: "organizations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "establishment_accesses",
                schema: "admin",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    EstablishmentId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<string>(
                        type: "character varying(100)",
                        maxLength: 100,
                        nullable: false
                    ),
                    Role = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: false
                    ),
                    Active = table.Column<bool>(type: "boolean", nullable: false),
                    GrantedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_establishment_accesses", x => x.Id);
                    table.ForeignKey(
                        name: "FK_establishment_accesses_establishments_EstablishmentId",
                        column: x => x.EstablishmentId,
                        principalSchema: "admin",
                        principalTable: "establishments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "subscription_modules",
                schema: "admin",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SubscriptionId = table.Column<Guid>(type: "uuid", nullable: false),
                    ModuleCode = table.Column<string>(
                        type: "character varying(50)",
                        maxLength: 50,
                        nullable: false
                    ),
                    Scope = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: false
                    ),
                    EstablishmentId = table.Column<Guid>(type: "uuid", nullable: true),
                    Active = table.Column<bool>(type: "boolean", nullable: false),
                    EnabledAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_subscription_modules", x => x.Id);
                    table.ForeignKey(
                        name: "FK_subscription_modules_subscriptions_SubscriptionId",
                        column: x => x.SubscriptionId,
                        principalSchema: "admin",
                        principalTable: "subscriptions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_commercial_audit_entries_CreatedAt",
                schema: "admin",
                table: "commercial_audit_entries",
                column: "CreatedAt"
            );

            migrationBuilder.CreateIndex(
                name: "IX_commercial_audit_entries_TargetId",
                schema: "admin",
                table: "commercial_audit_entries",
                column: "TargetId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_establishment_accesses_EstablishmentId_UserId",
                schema: "admin",
                table: "establishment_accesses",
                columns: new[] { "EstablishmentId", "UserId" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_establishment_accesses_OrganizationId_UserId_Active",
                schema: "admin",
                table: "establishment_accesses",
                columns: new[] { "OrganizationId", "UserId", "Active" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_establishments_OrganizationId",
                schema: "admin",
                table: "establishments",
                column: "OrganizationId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_integration_connections_OrganizationId",
                schema: "admin",
                table: "integration_connections",
                column: "OrganizationId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_organizations_VatNumber",
                schema: "admin",
                table: "organizations",
                column: "VatNumber"
            );

            migrationBuilder.CreateIndex(
                name: "IX_subscription_modules_SubscriptionId_ModuleCode_Establishmen~",
                schema: "admin",
                table: "subscription_modules",
                columns: new[] { "SubscriptionId", "ModuleCode", "EstablishmentId" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_subscriptions_OrganizationId",
                schema: "admin",
                table: "subscriptions",
                column: "OrganizationId",
                unique: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "commercial_audit_entries", schema: "admin");

            migrationBuilder.DropTable(name: "establishment_accesses", schema: "admin");

            migrationBuilder.DropTable(name: "establishment_integrations", schema: "admin");

            migrationBuilder.DropTable(name: "integration_connections", schema: "admin");

            migrationBuilder.DropTable(name: "subscription_modules", schema: "admin");

            migrationBuilder.DropTable(name: "establishments", schema: "admin");

            migrationBuilder.DropTable(name: "subscriptions", schema: "admin");

            migrationBuilder.DropTable(name: "organizations", schema: "admin");
        }
    }
}
