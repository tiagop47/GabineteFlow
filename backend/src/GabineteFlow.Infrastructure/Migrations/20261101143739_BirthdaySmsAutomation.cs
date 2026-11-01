using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class BirthdaySmsAutomation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "BirthdayConnectionId",
                schema: "communications",
                table: "outbox_messages",
                type: "uuid",
                nullable: true
            );

            migrationBuilder.AddColumn<Guid>(
                name: "BirthdayPatientId",
                schema: "communications",
                table: "outbox_messages",
                type: "uuid",
                nullable: true
            );

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ExpiresAt",
                schema: "communications",
                table: "outbox_messages",
                type: "timestamp with time zone",
                nullable: true
            );

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "BirthdayCheckedAt",
                schema: "communications",
                table: "CommunicationSettings",
                type: "timestamp with time zone",
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "BirthdayLastResult",
                schema: "communications",
                table: "CommunicationSettings",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true
            );

            migrationBuilder.AddColumn<bool>(
                name: "BirthdaySmsEnabled",
                schema: "communications",
                table: "CommunicationSettings",
                type: "boolean",
                nullable: false,
                defaultValue: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BirthdayConnectionId",
                schema: "communications",
                table: "outbox_messages"
            );

            migrationBuilder.DropColumn(
                name: "BirthdayPatientId",
                schema: "communications",
                table: "outbox_messages"
            );

            migrationBuilder.DropColumn(
                name: "ExpiresAt",
                schema: "communications",
                table: "outbox_messages"
            );

            migrationBuilder.DropColumn(
                name: "BirthdayCheckedAt",
                schema: "communications",
                table: "CommunicationSettings"
            );

            migrationBuilder.DropColumn(
                name: "BirthdayLastResult",
                schema: "communications",
                table: "CommunicationSettings"
            );

            migrationBuilder.DropColumn(
                name: "BirthdaySmsEnabled",
                schema: "communications",
                table: "CommunicationSettings"
            );
        }
    }
}
