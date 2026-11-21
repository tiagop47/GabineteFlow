using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class OnlineBookingProposals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ProposalActor",
                table: "Appointments",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true
            );

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ProposalExpiresAt",
                table: "Appointments",
                type: "timestamp with time zone",
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "ProposalStatus",
                table: "Appointments",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "None"
            );

            migrationBuilder.AddColumn<int>(
                name: "ProposalVersion",
                table: "Appointments",
                type: "integer",
                nullable: false,
                defaultValue: 0
            );

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ProposedAt",
                table: "Appointments",
                type: "timestamp with time zone",
                nullable: true
            );

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ProposedEndsAt",
                table: "Appointments",
                type: "timestamp with time zone",
                nullable: true
            );

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ProposedStartsAt",
                table: "Appointments",
                type: "timestamp with time zone",
                nullable: true
            );

            migrationBuilder.AddCheckConstraint(
                name: "appointment_proposal_actor",
                table: "Appointments",
                sql: "\"ProposalActor\" IS NULL OR \"ProposalActor\" IN ('Patient','Staff')"
            );

            migrationBuilder.AddCheckConstraint(
                name: "appointment_proposal_integrity",
                table: "Appointments",
                sql: "(\"ProposalStatus\" = 'None' AND \"ProposalVersion\" = 0 AND \"ProposedStartsAt\" IS NULL AND \"ProposedEndsAt\" IS NULL AND \"ProposedAt\" IS NULL AND \"ProposalExpiresAt\" IS NULL AND \"ProposalActor\" IS NULL) OR (\"ProposalStatus\" <> 'None' AND \"Origin\" = 'Online' AND \"ProposalVersion\" >= 1 AND \"ProposedStartsAt\" IS NOT NULL AND \"ProposedEndsAt\" IS NOT NULL AND \"ProposedEndsAt\" > \"ProposedStartsAt\" AND \"ProposedAt\" IS NOT NULL AND \"ProposalExpiresAt\" IS NOT NULL AND ((\"ProposalStatus\" = 'Proposed' AND \"PendingApproval\" AND \"Status\" = 'Scheduled' AND \"ProposalActor\" IS NULL) OR (\"ProposalStatus\" = 'Accepted' AND NOT \"PendingApproval\" AND \"ProposalActor\" = 'Patient') OR (\"ProposalStatus\" = 'Declined' AND NOT \"PendingApproval\" AND \"ProposalActor\" IN ('Patient','Staff')) OR (\"ProposalStatus\" = 'Expired' AND NOT \"PendingApproval\" AND \"Status\" = 'Cancelled' AND \"ProposalActor\" IS NULL)))"
            );

            migrationBuilder.AddCheckConstraint(
                name: "appointment_proposal_status",
                table: "Appointments",
                sql: "\"ProposalStatus\" IN ('None','Proposed','Accepted','Declined','Expired')"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(name: "appointment_proposal_actor", table: "Appointments");

            migrationBuilder.DropCheckConstraint(
                name: "appointment_proposal_integrity",
                table: "Appointments"
            );

            migrationBuilder.DropCheckConstraint(name: "appointment_proposal_status", table: "Appointments");

            migrationBuilder.DropColumn(name: "ProposalActor", table: "Appointments");

            migrationBuilder.DropColumn(name: "ProposalExpiresAt", table: "Appointments");

            migrationBuilder.DropColumn(name: "ProposalStatus", table: "Appointments");

            migrationBuilder.DropColumn(name: "ProposalVersion", table: "Appointments");

            migrationBuilder.DropColumn(name: "ProposedAt", table: "Appointments");

            migrationBuilder.DropColumn(name: "ProposedEndsAt", table: "Appointments");

            migrationBuilder.DropColumn(name: "ProposedStartsAt", table: "Appointments");
        }
    }
}
