using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class RecordAcceptedSmsCredits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CreditsSpent",
                schema: "communications",
                table: "outbox_messages",
                type: "integer",
                nullable: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CreditsSpent",
                schema: "communications",
                table: "outbox_messages"
            );
        }
    }
}
