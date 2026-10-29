using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PatientAnonymization : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsAnonymized",
                table: "Patients",
                type: "boolean",
                nullable: false,
                defaultValue: false
            );

            // Recognize the exact representation written by the previous anonymization flow.
            migrationBuilder.Sql(
                """
                UPDATE "Patients" SET "IsAnonymized" = true
                WHERE "Name" = 'Paciente anonimizado' AND NOT "Active"
                  AND "Email" IS NULL AND "Phone" IS NULL AND "TaxNumber" IS NULL;

                DELETE FROM "CustomerReferences" r USING "Patients" p
                WHERE r."PatientId" = p."Id" AND r."OrganizationId" = p."OrganizationId"
                  AND p."IsAnonymized";
                """
            );

            migrationBuilder.AddCheckConstraint(
                name: "patient_anonymized",
                table: "Patients",
                sql: "NOT \"IsAnonymized\" OR (NOT \"Active\" AND \"Email\" IS NULL AND \"Phone\" IS NULL AND \"TaxNumber\" IS NULL)"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(name: "patient_anonymized", table: "Patients");

            migrationBuilder.DropColumn(name: "IsAnonymized", table: "Patients");
        }
    }
}
