using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PublicHomeAndServiceCatalog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Description",
                table: "Services",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "PublicDescription",
                table: "Equipment",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true
            );

            migrationBuilder.AddColumn<bool>(
                name: "Published",
                table: "Equipment",
                type: "boolean",
                nullable: false,
                defaultValue: false
            );

            // Existing types stay usable: only types archived later become inactive.
            migrationBuilder.AddColumn<bool>(
                name: "Active",
                table: "CatalogTypes",
                type: "boolean",
                nullable: false,
                defaultValue: true
            );

            migrationBuilder.AddColumn<string>(
                name: "Description",
                table: "CatalogTypes",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true
            );

            migrationBuilder.CreateTable(
                name: "PublicProfiles",
                columns: table => new
                {
                    ClinicId = table.Column<Guid>(type: "uuid", nullable: false),
                    Tagline = table.Column<string>(
                        type: "character varying(120)",
                        maxLength: 120,
                        nullable: true
                    ),
                    About = table.Column<string>(
                        type: "character varying(2000)",
                        maxLength: 2000,
                        nullable: true
                    ),
                    AddressLine = table.Column<string>(
                        type: "character varying(200)",
                        maxLength: 200,
                        nullable: true
                    ),
                    PostalCode = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: true
                    ),
                    City = table.Column<string>(
                        type: "character varying(100)",
                        maxLength: 100,
                        nullable: true
                    ),
                    Phone = table.Column<string>(
                        type: "character varying(30)",
                        maxLength: 30,
                        nullable: true
                    ),
                    Email = table.Column<string>(
                        type: "character varying(200)",
                        maxLength: 200,
                        nullable: true
                    ),
                    OpeningHours = table.Column<string>(
                        type: "character varying(500)",
                        maxLength: 500,
                        nullable: true
                    ),
                    Highlights = table.Column<List<string>>(type: "text[]", nullable: false),
                    ShowServices = table.Column<bool>(type: "boolean", nullable: false),
                    ShowTeam = table.Column<bool>(type: "boolean", nullable: false),
                    ShowEquipment = table.Column<bool>(type: "boolean", nullable: false),
                    ShowContacts = table.Column<bool>(type: "boolean", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PublicProfiles", x => x.ClinicId);
                    table.CheckConstraint("public_profile_highlights", "cardinality(\"Highlights\") <= 6");
                    table.ForeignKey(
                        name: "FK_PublicProfiles_Clinics_ClinicId",
                        column: x => x.ClinicId,
                        principalTable: "Clinics",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "PublicProfiles");

            migrationBuilder.DropColumn(name: "Description", table: "Services");

            migrationBuilder.DropColumn(name: "PublicDescription", table: "Equipment");

            migrationBuilder.DropColumn(name: "Published", table: "Equipment");

            migrationBuilder.DropColumn(name: "Active", table: "CatalogTypes");

            migrationBuilder.DropColumn(name: "Description", table: "CatalogTypes");
        }
    }
}
