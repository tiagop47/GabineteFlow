using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Admin.Core.Migrations
{
    /// <inheritdoc />
    public partial class SmsCreditWallet : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "sms_ledger",
                schema: "admin",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Amount = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<string>(
                        type: "character varying(10)",
                        maxLength: 10,
                        nullable: false
                    ),
                    Reason = table.Column<string>(
                        type: "character varying(200)",
                        maxLength: 200,
                        nullable: false
                    ),
                    MessageId = table.Column<Guid>(type: "uuid", nullable: true),
                    ActorId = table.Column<string>(
                        type: "character varying(450)",
                        maxLength: 450,
                        nullable: false
                    ),
                    BalanceAfter = table.Column<int>(type: "integer", nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sms_ledger", x => x.Id);
                    table.CheckConstraint("sms_ledger_amount", "\"Amount\" <> 0 OR \"Kind\" = 'Settle'");
                    table.ForeignKey(
                        name: "FK_sms_ledger_organizations_OrganizationId",
                        column: x => x.OrganizationId,
                        principalSchema: "admin",
                        principalTable: "organizations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "sms_wallets",
                schema: "admin",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Balance = table.Column<int>(type: "integer", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sms_wallets", x => x.OrganizationId);
                    table.ForeignKey(
                        name: "FK_sms_wallets_organizations_OrganizationId",
                        column: x => x.OrganizationId,
                        principalSchema: "admin",
                        principalTable: "organizations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_sms_ledger_MessageId_Kind",
                schema: "admin",
                table: "sms_ledger",
                columns: new[] { "MessageId", "Kind" },
                unique: true,
                filter: "\"MessageId\" IS NOT NULL"
            );

            migrationBuilder.CreateIndex(
                name: "IX_sms_ledger_OrganizationId_At",
                schema: "admin",
                table: "sms_ledger",
                columns: new[] { "OrganizationId", "At" }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "sms_ledger", schema: "admin");

            migrationBuilder.DropTable(name: "sms_wallets", schema: "admin");
        }
    }
}
