using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Admin.Core.Migrations
{
    /// <inheritdoc />
    public partial class InstallationSupportContact : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SupportDisplayName",
                schema: "admin",
                table: "organizations",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SupportEmail",
                schema: "admin",
                table: "organizations",
                type: "character varying(254)",
                maxLength: 254,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SupportPhone",
                schema: "admin",
                table: "organizations",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SupportSchedule",
                schema: "admin",
                table: "organizations",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SupportWhatsApp",
                schema: "admin",
                table: "organizations",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SupportDisplayName",
                schema: "admin",
                table: "organizations");

            migrationBuilder.DropColumn(
                name: "SupportEmail",
                schema: "admin",
                table: "organizations");

            migrationBuilder.DropColumn(
                name: "SupportPhone",
                schema: "admin",
                table: "organizations");

            migrationBuilder.DropColumn(
                name: "SupportSchedule",
                schema: "admin",
                table: "organizations");

            migrationBuilder.DropColumn(
                name: "SupportWhatsApp",
                schema: "admin",
                table: "organizations");
        }
    }
}
