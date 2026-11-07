using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class BirthdaySmsPreference : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "BirthdaySmsAllowed",
                schema: "communications",
                table: "recipient_preferences",
                type: "boolean",
                nullable: false,
                defaultValue: true
            );

            // The birthday followed the campaign box, saved unticked by default. Only a patient who refused every
            // SMS (or was erased/opposed: all off) is treated as having refused it.
            migrationBuilder.Sql(
                """
                UPDATE communications.recipient_preferences
                SET "BirthdaySmsAllowed" = ("TransactionalSmsAllowed" OR "PromotionalSmsConsent")
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BirthdaySmsAllowed",
                schema: "communications",
                table: "recipient_preferences"
            );
        }
    }
}
