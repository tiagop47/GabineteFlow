using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Admin.Core.Migrations
{
    /// <inheritdoc />
    public partial class AlignIntegrationConnectionVerifiedAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "LastTestedAt",
                schema: "admin",
                table: "integration_connections",
                newName: "LastVerifiedAt"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "LastVerifiedAt",
                schema: "admin",
                table: "integration_connections",
                newName: "LastTestedAt"
            );
        }
    }
}
