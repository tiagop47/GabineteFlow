using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PatientManualArchive : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ArchivedUtc",
                table: "Patients",
                type: "timestamp with time zone",
                nullable: true
            );

            migrationBuilder.AddCheckConstraint(
                name: "patient_archived",
                table: "Patients",
                sql: "\"ArchivedUtc\" IS NULL OR (NOT \"Active\" AND NOT \"IsAnonymized\")"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(name: "patient_archived", table: "Patients");

            migrationBuilder.DropColumn(name: "ArchivedUtc", table: "Patients");
        }
    }
}
