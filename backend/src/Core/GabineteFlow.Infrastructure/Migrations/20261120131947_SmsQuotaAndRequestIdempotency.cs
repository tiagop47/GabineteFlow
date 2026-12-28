using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class SmsQuotaAndRequestIdempotency : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "RequestId",
                schema: "communications",
                table: "sms_ledger",
                type: "uuid",
                nullable: true
            );

            migrationBuilder.AddColumn<int>(
                name: "Units",
                schema: "communications",
                table: "send_quota_usage",
                type: "integer",
                nullable: true
            );

            migrationBuilder.AddColumn<byte[]>(
                name: "CreateRequestHash",
                schema: "communications",
                table: "MessageTemplates",
                type: "bytea",
                nullable: true
            );

            migrationBuilder.AddColumn<Guid>(
                name: "CreateRequestId",
                schema: "communications",
                table: "MessageTemplates",
                type: "uuid",
                nullable: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_sms_ledger_OrganizationId_RequestId",
                schema: "communications",
                table: "sms_ledger",
                columns: new[] { "OrganizationId", "RequestId" },
                unique: true,
                filter: " \"RequestId\" IS NOT NULL "
            );

            migrationBuilder.CreateIndex(
                name: "IX_MessageTemplates_ClinicId_CreateRequestId",
                schema: "communications",
                table: "MessageTemplates",
                columns: new[] { "ClinicId", "CreateRequestId" },
                unique: true,
                filter: " \"CreateRequestId\" IS NOT NULL "
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_sms_ledger_OrganizationId_RequestId",
                schema: "communications",
                table: "sms_ledger"
            );

            migrationBuilder.DropIndex(
                name: "IX_MessageTemplates_ClinicId_CreateRequestId",
                schema: "communications",
                table: "MessageTemplates"
            );

            migrationBuilder.DropColumn(name: "RequestId", schema: "communications", table: "sms_ledger");

            migrationBuilder.DropColumn(name: "Units", schema: "communications", table: "send_quota_usage");

            migrationBuilder.DropColumn(
                name: "CreateRequestHash",
                schema: "communications",
                table: "MessageTemplates"
            );

            migrationBuilder.DropColumn(
                name: "CreateRequestId",
                schema: "communications",
                table: "MessageTemplates"
            );
        }
    }
}
