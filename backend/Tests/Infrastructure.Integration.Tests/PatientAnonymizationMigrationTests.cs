using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed class PatientAnonymizationMigrationTests
{
    [PostgresFact]
    public async Task Upgrade_marks_legacy_anonymized_patients_and_removes_only_their_identifying_links()
    {
        var database = "gabineteflow_test_anonymization_migration_" + Guid.NewGuid().ToString("N");
        var created = false;
        await using var server = new NpgsqlConnection(TestPostgres.ConnectionString);
        await server.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE DATABASE \"{database}\"", server))
        {
            await create.ExecuteNonQueryAsync();
            created = true;
        }
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(TestPostgres.ConnectionString)
            {
                Database = database,
                Pooling = false,
            }.ConnectionString;
            await using var db = new ApplicationDbContext(
                new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connection).Options
            );
            var previous = db
                .Database.GetMigrations()
                .TakeWhile(x => !x.EndsWith("_PatientAnonymization"))
                .Last();
            await db.GetService<IMigrator>().MigrateAsync(previous);
            var org = Guid.NewGuid();
            var clinic = Guid.NewGuid();
            var erased = Guid.NewGuid();
            var ordinary = Guid.NewGuid();
            var xd = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "Clinics" ("Id", "Name", "TimeZone") VALUES ({clinic}, 'Migration test', 'Europe/Lisbon');
                INSERT INTO "ClinicOrganizations" ("ClinicId", "OrganizationId") VALUES ({clinic}, {org});
                INSERT INTO "Patients" ("Id", "OrganizationId", "Name", "Active", "CreatedAt", "Version")
                VALUES ({erased}, {org}, 'Paciente anonimizado', false, now(), 2),
                       ({ordinary}, {org}, 'Ordinary inactive patient', false, now(), 1);
                INSERT INTO "CustomerReferences" ("Id", "OrganizationId", "ClinicId", "PatientId", "ConnectionId", "CustomerId", "CustomerKey", "VerifiedAt")
                VALUES (gen_random_uuid(), {org}, {clinic}, {erased}, {xd}, 123, 'key-123', now()),
                       (gen_random_uuid(), {org}, {clinic}, {ordinary}, {xd}, 124, 'key-124', now());
                """
            );
            await db.Database.MigrateAsync();
            Assert.True((await db.Patients.SingleAsync(x => x.Id == erased)).IsAnonymized);
            Assert.False((await db.Patients.SingleAsync(x => x.Id == ordinary)).IsAnonymized);
            Assert.Equal(0, await db.CustomerReferences.CountAsync(x => x.PatientId == erased));
            Assert.Equal(1, await db.CustomerReferences.CountAsync(x => x.PatientId == ordinary));
            Assert.False(db.Database.HasPendingModelChanges());
        }
        finally
        {
            if (created && database.StartsWith("gabineteflow_test_", StringComparison.Ordinal))
            {
                await using var drop = new NpgsqlCommand(
                    $"DROP DATABASE \"{database}\" WITH (FORCE)",
                    server
                );
                await drop.ExecuteNonQueryAsync();
            }
        }
    }
}
