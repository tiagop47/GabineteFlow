using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CashOpenings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CashOpenings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    Amount = table.Column<decimal>(
                        type: "numeric(8,2)",
                        precision: 8,
                        scale: 2,
                        nullable: false
                    ),
                    SuggestedAmount = table.Column<decimal>(
                        type: "numeric(12,2)",
                        precision: 12,
                        scale: 2,
                        nullable: true
                    ),
                    OpenedBy = table.Column<string>(
                        type: "character varying(450)",
                        maxLength: 450,
                        nullable: false
                    ),
                    OpenedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ClinicId = table.Column<Guid>(type: "uuid", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CashOpenings", x => x.Id);
                    table.UniqueConstraint("AK_CashOpenings_ClinicId_Id", x => new { x.ClinicId, x.Id });
                    table.CheckConstraint("cash_opening_amount", "\"Amount\" >= 0");
                    table.ForeignKey(
                        name: "FK_CashOpenings_ClinicOrganizations_OrganizationId_ClinicId",
                        columns: x => new { x.OrganizationId, x.ClinicId },
                        principalTable: "ClinicOrganizations",
                        principalColumns: new[] { "OrganizationId", "ClinicId" },
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_CashOpenings_Clinics_ClinicId",
                        column: x => x.ClinicId,
                        principalTable: "Clinics",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_CashOpenings_ClinicId_Date",
                table: "CashOpenings",
                columns: new[] { "ClinicId", "Date" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_CashOpenings_OrganizationId_ClinicId",
                table: "CashOpenings",
                columns: new[] { "OrganizationId", "ClinicId" }
            );

            migrationBuilder.Sql(
                """
                ALTER TABLE "CashOpenings" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "CashOpenings" FORCE ROW LEVEL SECURITY;
                CREATE POLICY tenant_isolation ON "CashOpenings"
                USING (gf_tenant_bypass() OR "OrganizationId" = gf_tenant_organization())
                WITH CHECK (gf_tenant_bypass() OR "OrganizationId" = gf_tenant_organization());
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "CashOpenings");
        }
    }
}
