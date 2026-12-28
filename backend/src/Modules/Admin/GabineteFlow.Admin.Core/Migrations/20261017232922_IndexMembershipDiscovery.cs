using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Admin.Core.Migrations
{
    /// <inheritdoc />
    public partial class IndexMembershipDiscovery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_establishment_accesses_UserId_Active",
                schema: "admin",
                table: "establishment_accesses",
                columns: new[] { "UserId", "Active" }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_establishment_accesses_UserId_Active",
                schema: "admin",
                table: "establishment_accesses"
            );
        }
    }
}
