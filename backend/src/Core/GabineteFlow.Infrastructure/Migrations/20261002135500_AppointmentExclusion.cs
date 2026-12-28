using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GabineteFlow.Infrastructure.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261002135500_AppointmentExclusion")]
public sealed class AppointmentExclusion : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            ALTER TABLE "Appointments" ADD CONSTRAINT "appointment_practitioner_overlap"
            EXCLUDE USING gist ("ClinicId" WITH =, "PractitionerId" WITH =,
              tstzrange("StartsAt", "EndsAt", '[)') WITH &&)
            WHERE ("Status" IN ('Scheduled', 'Confirmed', 'Completed'));
            ALTER TABLE "Appointments" ADD CONSTRAINT "appointment_patient_overlap"
            EXCLUDE USING gist ("ClinicId" WITH =, "PatientId" WITH =,
              tstzrange("StartsAt", "EndsAt", '[)') WITH &&)
            WHERE ("Status" IN ('Scheduled', 'Confirmed', 'Completed'));
            """
        );
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql(
            """
            ALTER TABLE "Appointments" DROP CONSTRAINT "appointment_practitioner_overlap";
            ALTER TABLE "Appointments" DROP CONSTRAINT "appointment_patient_overlap";
            """
        );
}
