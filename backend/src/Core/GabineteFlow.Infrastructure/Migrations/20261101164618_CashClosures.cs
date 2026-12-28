using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CashClosures : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CashClosures",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    ClosedBy = table.Column<string>(
                        type: "character varying(450)",
                        maxLength: 450,
                        nullable: false
                    ),
                    ClosedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    CountedCash = table.Column<decimal>(
                        type: "numeric(12,2)",
                        precision: 12,
                        scale: 2,
                        nullable: false
                    ),
                    CountedCard = table.Column<decimal>(
                        type: "numeric(12,2)",
                        precision: 12,
                        scale: 2,
                        nullable: false
                    ),
                    CountedMbWay = table.Column<decimal>(
                        type: "numeric(12,2)",
                        precision: 12,
                        scale: 2,
                        nullable: false
                    ),
                    ExpectedCash = table.Column<decimal>(
                        type: "numeric(12,2)",
                        precision: 12,
                        scale: 2,
                        nullable: false
                    ),
                    ExpectedCard = table.Column<decimal>(
                        type: "numeric(12,2)",
                        precision: 12,
                        scale: 2,
                        nullable: false
                    ),
                    ExpectedMbWay = table.Column<decimal>(
                        type: "numeric(12,2)",
                        precision: 12,
                        scale: 2,
                        nullable: false
                    ),
                    Status = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: false
                    ),
                    Notes = table.Column<string>(
                        type: "character varying(1000)",
                        maxLength: 1000,
                        nullable: true
                    ),
                    ReopenedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    ReopenedBy = table.Column<string>(
                        type: "character varying(450)",
                        maxLength: 450,
                        nullable: true
                    ),
                    ReopenReason = table.Column<string>(
                        type: "character varying(500)",
                        maxLength: 500,
                        nullable: true
                    ),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ClinicId = table.Column<Guid>(type: "uuid", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CashClosures", x => x.Id);
                    table.UniqueConstraint("AK_CashClosures_ClinicId_Id", x => new { x.ClinicId, x.Id });
                    table.CheckConstraint(
                        "cash_closure_status",
                        "\"Status\" IN ('Exato','Quebra','Sobra','Divergente')"
                    );
                    table.ForeignKey(
                        name: "FK_CashClosures_ClinicOrganizations_OrganizationId_ClinicId",
                        columns: x => new { x.OrganizationId, x.ClinicId },
                        principalTable: "ClinicOrganizations",
                        principalColumns: new[] { "OrganizationId", "ClinicId" },
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_CashClosures_Clinics_ClinicId",
                        column: x => x.ClinicId,
                        principalTable: "Clinics",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_CashClosures_OpenPerDay",
                table: "CashClosures",
                columns: new[] { "ClinicId", "Date" },
                unique: true,
                filter: "\"ReopenedAt\" IS NULL"
            );

            migrationBuilder.CreateIndex(
                name: "IX_CashClosures_OrganizationId_ClinicId",
                table: "CashClosures",
                columns: new[] { "OrganizationId", "ClinicId" }
            );

            migrationBuilder.Sql(
                """
                ALTER TABLE "CashClosures" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "CashClosures" FORCE ROW LEVEL SECURITY;
                CREATE POLICY tenant_isolation ON "CashClosures"
                USING (gf_tenant_bypass() OR "OrganizationId" = gf_tenant_organization())
                WITH CHECK (gf_tenant_bypass() OR "OrganizationId" = gf_tenant_organization());
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "CashClosures");
        }
    }
}
