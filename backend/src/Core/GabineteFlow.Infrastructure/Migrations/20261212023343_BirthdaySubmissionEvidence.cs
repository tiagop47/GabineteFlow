using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class BirthdaySubmissionEvidence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AnySubmissionStarted",
                schema: "communications",
                table: "outbox_messages",
                type: "boolean",
                nullable: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The previous version replans a birthday on SubmissionStarted = false alone, and its claim resets that
            // value: a row with an earlier submission is only protected by this column.
            migrationBuilder.Sql(
                """
                LOCK TABLE communications.outbox_messages IN ACCESS EXCLUSIVE MODE;
                DO $$ BEGIN
                    IF EXISTS (
                        SELECT 1 FROM communications.outbox_messages
                        WHERE "Channel" = 'sms' AND "MessageType" = 'birthday' AND "AnySubmissionStarted"
                            AND ("Status" IN (0, 1) OR ("Status" = 3 AND NOT "SubmissionStarted"))
                    ) THEN
                        RAISE EXCEPTION 'Cannot downgrade: birthday SMS with an earlier submission would become eligible for resending.';
                    END IF;
                END $$;
                """
            );
            migrationBuilder.DropColumn(
                name: "AnySubmissionStarted",
                schema: "communications",
                table: "outbox_messages"
            );
        }
    }
}
