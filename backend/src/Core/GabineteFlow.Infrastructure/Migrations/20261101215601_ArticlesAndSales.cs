using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ArticlesAndSales : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "SaleId",
                table: "CashMovements",
                type: "uuid",
                nullable: true
            );

            migrationBuilder.CreateTable(
                name: "ArticleFamilies",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(
                        type: "character varying(60)",
                        maxLength: 60,
                        nullable: false
                    ),
                    ParentId = table.Column<Guid>(type: "uuid", nullable: true),
                    SortOrder = table.Column<int>(type: "integer", nullable: false),
                    Active = table.Column<bool>(type: "boolean", nullable: false),
                    XdGroupId = table.Column<int>(type: "integer", nullable: true),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ClinicId = table.Column<Guid>(type: "uuid", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ArticleFamilies", x => x.Id);
                    table.UniqueConstraint("AK_ArticleFamilies_ClinicId_Id", x => new { x.ClinicId, x.Id });
                    table.ForeignKey(
                        name: "FK_ArticleFamilies_ArticleFamilies_ClinicId_ParentId",
                        columns: x => new { x.ClinicId, x.ParentId },
                        principalTable: "ArticleFamilies",
                        principalColumns: new[] { "ClinicId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_ArticleFamilies_ClinicOrganizations_OrganizationId_ClinicId",
                        columns: x => new { x.OrganizationId, x.ClinicId },
                        principalTable: "ClinicOrganizations",
                        principalColumns: new[] { "OrganizationId", "ClinicId" },
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_ArticleFamilies_Clinics_ClinicId",
                        column: x => x.ClinicId,
                        principalTable: "Clinics",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "Sales",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PatientId = table.Column<Guid>(type: "uuid", nullable: true),
                    Method = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: false
                    ),
                    Total = table.Column<decimal>(
                        type: "numeric(8,2)",
                        precision: 8,
                        scale: 2,
                        nullable: false
                    ),
                    CreatedBy = table.Column<string>(
                        type: "character varying(450)",
                        maxLength: 450,
                        nullable: false
                    ),
                    CreatedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    IdempotencyKey = table.Column<string>(
                        type: "character varying(64)",
                        maxLength: 64,
                        nullable: false
                    ),
                    VoidedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    VoidedBy = table.Column<string>(
                        type: "character varying(450)",
                        maxLength: 450,
                        nullable: true
                    ),
                    VoidReason = table.Column<string>(
                        type: "character varying(500)",
                        maxLength: 500,
                        nullable: true
                    ),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ClinicId = table.Column<Guid>(type: "uuid", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Sales", x => x.Id);
                    table.UniqueConstraint("AK_Sales_ClinicId_Id", x => new { x.ClinicId, x.Id });
                    table.CheckConstraint(
                        "sale_method",
                        "\"Method\" IN ('Cash','Card','MbWay','BankTransfer','Other')"
                    );
                    table.CheckConstraint("sale_total", "\"Total\" > 0");
                    table.ForeignKey(
                        name: "FK_Sales_ClinicOrganizations_OrganizationId_ClinicId",
                        columns: x => new { x.OrganizationId, x.ClinicId },
                        principalTable: "ClinicOrganizations",
                        principalColumns: new[] { "OrganizationId", "ClinicId" },
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_Sales_Clinics_ClinicId",
                        column: x => x.ClinicId,
                        principalTable: "Clinics",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_Sales_Patients_OrganizationId_PatientId",
                        columns: x => new { x.OrganizationId, x.PatientId },
                        principalTable: "Patients",
                        principalColumns: new[] { "OrganizationId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "Articles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    Code = table.Column<string>(type: "character varying(25)", maxLength: 25, nullable: true),
                    Name = table.Column<string>(
                        type: "character varying(200)",
                        maxLength: 200,
                        nullable: false
                    ),
                    Kind = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: false
                    ),
                    Price = table.Column<decimal>(
                        type: "numeric(8,2)",
                        precision: 8,
                        scale: 2,
                        nullable: false
                    ),
                    TaxRate = table.Column<decimal>(
                        type: "numeric(5,2)",
                        precision: 5,
                        scale: 2,
                        nullable: false
                    ),
                    FamilyId = table.Column<Guid>(type: "uuid", nullable: true),
                    Active = table.Column<bool>(type: "boolean", nullable: false),
                    XdItemKey = table.Column<string>(
                        type: "character varying(25)",
                        maxLength: 25,
                        nullable: true
                    ),
                    DiscontinuedInXd = table.Column<bool>(type: "boolean", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ClinicId = table.Column<Guid>(type: "uuid", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Articles", x => x.Id);
                    table.UniqueConstraint("AK_Articles_ClinicId_Id", x => new { x.ClinicId, x.Id });
                    table.CheckConstraint("article_kind", "\"Kind\" IN ('Product','Service')");
                    table.CheckConstraint("article_price", "\"Price\" >= 0");
                    table.CheckConstraint("article_tax_rate", "\"TaxRate\" BETWEEN 0 AND 100");
                    table.ForeignKey(
                        name: "FK_Articles_ArticleFamilies_ClinicId_FamilyId",
                        columns: x => new { x.ClinicId, x.FamilyId },
                        principalTable: "ArticleFamilies",
                        principalColumns: new[] { "ClinicId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_Articles_ClinicOrganizations_OrganizationId_ClinicId",
                        columns: x => new { x.OrganizationId, x.ClinicId },
                        principalTable: "ClinicOrganizations",
                        principalColumns: new[] { "OrganizationId", "ClinicId" },
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_Articles_Clinics_ClinicId",
                        column: x => x.ClinicId,
                        principalTable: "Clinics",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "SaleLines",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SaleId = table.Column<Guid>(type: "uuid", nullable: false),
                    ArticleId = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(25)", maxLength: 25, nullable: true),
                    Name = table.Column<string>(
                        type: "character varying(200)",
                        maxLength: 200,
                        nullable: false
                    ),
                    Quantity = table.Column<int>(type: "integer", nullable: false),
                    UnitPrice = table.Column<decimal>(
                        type: "numeric(8,2)",
                        precision: 8,
                        scale: 2,
                        nullable: false
                    ),
                    TaxRate = table.Column<decimal>(
                        type: "numeric(5,2)",
                        precision: 5,
                        scale: 2,
                        nullable: false
                    ),
                    LineTotal = table.Column<decimal>(
                        type: "numeric(8,2)",
                        precision: 8,
                        scale: 2,
                        nullable: false
                    ),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ClinicId = table.Column<Guid>(type: "uuid", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SaleLines", x => x.Id);
                    table.UniqueConstraint("AK_SaleLines_ClinicId_Id", x => new { x.ClinicId, x.Id });
                    table.CheckConstraint("sale_line_quantity", "\"Quantity\" BETWEEN 1 AND 999");
                    table.ForeignKey(
                        name: "FK_SaleLines_Articles_ClinicId_ArticleId",
                        columns: x => new { x.ClinicId, x.ArticleId },
                        principalTable: "Articles",
                        principalColumns: new[] { "ClinicId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_SaleLines_ClinicOrganizations_OrganizationId_ClinicId",
                        columns: x => new { x.OrganizationId, x.ClinicId },
                        principalTable: "ClinicOrganizations",
                        principalColumns: new[] { "OrganizationId", "ClinicId" },
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_SaleLines_Clinics_ClinicId",
                        column: x => x.ClinicId,
                        principalTable: "Clinics",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_SaleLines_Sales_ClinicId_SaleId",
                        columns: x => new { x.ClinicId, x.SaleId },
                        principalTable: "Sales",
                        principalColumns: new[] { "ClinicId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_CashMovements_ClinicId_SaleId",
                table: "CashMovements",
                columns: new[] { "ClinicId", "SaleId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_ArticleFamilies_ClinicId_ParentId",
                table: "ArticleFamilies",
                columns: new[] { "ClinicId", "ParentId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_ArticleFamilies_ClinicId_XdGroupId",
                table: "ArticleFamilies",
                columns: new[] { "ClinicId", "XdGroupId" },
                unique: true,
                filter: "\"XdGroupId\" IS NOT NULL"
            );

            migrationBuilder.CreateIndex(
                name: "IX_ArticleFamilies_OrganizationId_ClinicId",
                table: "ArticleFamilies",
                columns: new[] { "OrganizationId", "ClinicId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_Articles_ClinicId_FamilyId",
                table: "Articles",
                columns: new[] { "ClinicId", "FamilyId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_Articles_ClinicId_XdItemKey",
                table: "Articles",
                columns: new[] { "ClinicId", "XdItemKey" },
                unique: true,
                filter: "\"XdItemKey\" IS NOT NULL"
            );

            migrationBuilder.CreateIndex(
                name: "IX_Articles_OrganizationId_ClinicId",
                table: "Articles",
                columns: new[] { "OrganizationId", "ClinicId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_SaleLines_ClinicId_ArticleId",
                table: "SaleLines",
                columns: new[] { "ClinicId", "ArticleId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_SaleLines_ClinicId_SaleId",
                table: "SaleLines",
                columns: new[] { "ClinicId", "SaleId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_SaleLines_OrganizationId_ClinicId",
                table: "SaleLines",
                columns: new[] { "OrganizationId", "ClinicId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_Sales_ClinicId_CreatedAt",
                table: "Sales",
                columns: new[] { "ClinicId", "CreatedAt" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_Sales_ClinicId_IdempotencyKey",
                table: "Sales",
                columns: new[] { "ClinicId", "IdempotencyKey" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_Sales_OrganizationId_ClinicId",
                table: "Sales",
                columns: new[] { "OrganizationId", "ClinicId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_Sales_OrganizationId_PatientId",
                table: "Sales",
                columns: new[] { "OrganizationId", "PatientId" }
            );

            migrationBuilder.AddForeignKey(
                name: "FK_CashMovements_Sales_ClinicId_SaleId",
                table: "CashMovements",
                columns: new[] { "ClinicId", "SaleId" },
                principalTable: "Sales",
                principalColumns: new[] { "ClinicId", "Id" },
                onDelete: ReferentialAction.Restrict
            );

            foreach (var table in new[] { "ArticleFamilies", "Articles", "Sales", "SaleLines" })
                migrationBuilder.Sql(
                    $"""
                    ALTER TABLE "{table}" ENABLE ROW LEVEL SECURITY;
                    ALTER TABLE "{table}" FORCE ROW LEVEL SECURITY;
                    CREATE POLICY tenant_isolation ON "{table}"
                    USING (gf_tenant_bypass() OR "OrganizationId" = gf_tenant_organization())
                    WITH CHECK (gf_tenant_bypass() OR "OrganizationId" = gf_tenant_organization());
                    """
                );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_CashMovements_Sales_ClinicId_SaleId",
                table: "CashMovements"
            );

            migrationBuilder.DropTable(name: "SaleLines");

            migrationBuilder.DropTable(name: "Articles");

            migrationBuilder.DropTable(name: "Sales");

            migrationBuilder.DropTable(name: "ArticleFamilies");

            migrationBuilder.DropIndex(name: "IX_CashMovements_ClinicId_SaleId", table: "CashMovements");

            migrationBuilder.DropColumn(name: "SaleId", table: "CashMovements");
        }
    }
}
