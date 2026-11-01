using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PatientBirthDate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(name: "patient_anonymized", table: "Patients");

            migrationBuilder.AddColumn<DateOnly>(
                name: "BirthDate",
                table: "Patients",
                type: "date",
                nullable: true
            );

            migrationBuilder.AddCheckConstraint(
                name: "patient_anonymized",
                table: "Patients",
                sql: "NOT \"IsAnonymized\" OR (NOT \"Active\" AND \"Email\" IS NULL AND \"Phone\" IS NULL AND \"TaxNumber\" IS NULL AND \"BirthDate\" IS NULL)"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(name: "patient_anonymized", table: "Patients");

            migrationBuilder.DropColumn(name: "BirthDate", table: "Patients");

            migrationBuilder.AddCheckConstraint(
                name: "patient_anonymized",
                table: "Patients",
                sql: "NOT \"IsAnonymized\" OR (NOT \"Active\" AND \"Email\" IS NULL AND \"Phone\" IS NULL AND \"TaxNumber\" IS NULL)"
            );
        }
    }
}
