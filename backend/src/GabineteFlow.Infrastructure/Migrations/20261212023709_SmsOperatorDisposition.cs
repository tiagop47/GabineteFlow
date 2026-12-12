using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class SmsOperatorDisposition : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "OperatorClosedAt",
                schema: "communications",
                table: "outbox_messages",
                type: "timestamp with time zone",
                nullable: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                LOCK TABLE communications.outbox_messages IN ACCESS EXCLUSIVE MODE;
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM communications.outbox_messages WHERE "OperatorClosedAt" IS NOT NULL) THEN
                        RAISE EXCEPTION 'Cannot downgrade: reconcile operator-closed SMS before removing OperatorClosedAt.';
                    END IF;
                END $$;
                """
            );
            migrationBuilder.DropColumn(
                name: "OperatorClosedAt",
                schema: "communications",
                table: "outbox_messages"
            );
        }
    }
}
