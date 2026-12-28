using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class EditableCatalogs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(name: "TypeId", table: "Services", type: "uuid", nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Version",
                table: "Services",
                type: "integer",
                nullable: false,
                defaultValue: 1
            );

            migrationBuilder.AddColumn<Guid>(
                name: "TypeId",
                table: "Practitioners",
                type: "uuid",
                nullable: true
            );

            migrationBuilder.AddColumn<int>(
                name: "Version",
                table: "Practitioners",
                type: "integer",
                nullable: false,
                defaultValue: 1
            );

            migrationBuilder.AddColumn<int>(
                name: "Version",
                table: "Patients",
                type: "integer",
                nullable: false,
                defaultValue: 1
            );

            migrationBuilder.CreateTable(
                name: "CatalogTypes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: false
                    ),
                    Name = table.Column<string>(
                        type: "character varying(100)",
                        maxLength: 100,
                        nullable: false
                    ),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    ClinicId = table.Column<Guid>(type: "uuid", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CatalogTypes", x => x.Id);
                    table.UniqueConstraint("AK_CatalogTypes_ClinicId_Id", x => new { x.ClinicId, x.Id });
                    table.CheckConstraint("catalog_type_kind", "\"Kind\" IN ('Service', 'Practitioner')");
                    table.ForeignKey(
                        name: "FK_CatalogTypes_Clinics_ClinicId",
                        column: x => x.ClinicId,
                        principalTable: "Clinics",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_Services_ClinicId_TypeId",
                table: "Services",
                columns: new[] { "ClinicId", "TypeId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_Practitioners_ClinicId_TypeId",
                table: "Practitioners",
                columns: new[] { "ClinicId", "TypeId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_CatalogTypes_ClinicId_Kind_Name",
                table: "CatalogTypes",
                columns: new[] { "ClinicId", "Kind", "Name" },
                unique: true
            );

            migrationBuilder.AddForeignKey(
                name: "FK_Practitioners_CatalogTypes_ClinicId_TypeId",
                table: "Practitioners",
                columns: new[] { "ClinicId", "TypeId" },
                principalTable: "CatalogTypes",
                principalColumns: new[] { "ClinicId", "Id" },
                onDelete: ReferentialAction.Restrict
            );

            migrationBuilder.AddForeignKey(
                name: "FK_Services_CatalogTypes_ClinicId_TypeId",
                table: "Services",
                columns: new[] { "ClinicId", "TypeId" },
                principalTable: "CatalogTypes",
                principalColumns: new[] { "ClinicId", "Id" },
                onDelete: ReferentialAction.Restrict
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Practitioners_CatalogTypes_ClinicId_TypeId",
                table: "Practitioners"
            );

            migrationBuilder.DropForeignKey(
                name: "FK_Services_CatalogTypes_ClinicId_TypeId",
                table: "Services"
            );

            migrationBuilder.DropTable(name: "CatalogTypes");

            migrationBuilder.DropIndex(name: "IX_Services_ClinicId_TypeId", table: "Services");

            migrationBuilder.DropIndex(name: "IX_Practitioners_ClinicId_TypeId", table: "Practitioners");

            migrationBuilder.DropColumn(name: "TypeId", table: "Services");

            migrationBuilder.DropColumn(name: "Version", table: "Services");

            migrationBuilder.DropColumn(name: "TypeId", table: "Practitioners");

            migrationBuilder.DropColumn(name: "Version", table: "Practitioners");

            migrationBuilder.DropColumn(name: "Version", table: "Patients");
        }
    }
}
