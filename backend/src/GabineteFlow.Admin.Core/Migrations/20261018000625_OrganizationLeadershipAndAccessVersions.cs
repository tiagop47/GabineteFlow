using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Admin.Core.Migrations
{
    /// <inheritdoc />
    public partial class OrganizationLeadershipAndAccessVersions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Version",
                schema: "admin",
                table: "establishment_accesses",
                type: "integer",
                nullable: false,
                defaultValue: 1
            );

            migrationBuilder.CreateTable(
                name: "organization_leaders",
                schema: "admin",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<string>(
                        type: "character varying(100)",
                        maxLength: 100,
                        nullable: false
                    ),
                    Active = table.Column<bool>(type: "boolean", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_organization_leaders", x => new { x.OrganizationId, x.UserId });
                    table.ForeignKey(
                        name: "FK_organization_leaders_organizations_OrganizationId",
                        column: x => x.OrganizationId,
                        principalSchema: "admin",
                        principalTable: "organizations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_organization_leaders_UserId_Active",
                schema: "admin",
                table: "organization_leaders",
                columns: new[] { "UserId", "Active" }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "organization_leaders", schema: "admin");

            migrationBuilder.DropColumn(name: "Version", schema: "admin", table: "establishment_accesses");
        }
    }
}
