using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed class OrganizationPatientMigrationTests
{
    private static async Task WithLegacyDatabase(Func<ApplicationDbContext, Task> check)
    {
        var server = TestPostgres.ConnectionString!;
        var database = "gabineteflow_test_pat_mig_" + Guid.NewGuid().ToString("N");
        await using var connection = new NpgsqlConnection(server);
        await connection.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE DATABASE \"{database}\"", connection))
        {
            await create.ExecuteNonQueryAsync();
        }

        try
        {
            var target = new NpgsqlConnectionStringBuilder(server)
            {
                Database = database,
                Pooling = false,
            }.ConnectionString;
            await using var db = new ApplicationDbContext(
                new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(target).Options
            );
            var previous = db
                .Database.GetMigrations()
                .TakeWhile(x => !x.EndsWith("_OrganizationPatients"))
                .Last();
            await db.GetService<IMigrator>().MigrateAsync(previous);
            await check(db);
        }
        finally
        {
            if (!database.StartsWith("gabineteflow_test_pat_mig_", StringComparison.Ordinal))
            {
                throw new InvalidOperationException();
            }

            await using var drop = new NpgsqlCommand(
                $"DROP DATABASE \"{database}\" WITH (FORCE)",
                connection
            );
            await drop.ExecuteNonQueryAsync();
        }
    }

    private static async Task Seed(
        ApplicationDbContext db,
        Guid clinic,
        Guid organization,
        Guid patient,
        bool map = true,
        string tax = "123.456.789"
    )
    {
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO "Clinics" ("Id", "Name", "TimeZone") VALUES ({clinic}, 'Legacy test', 'Europe/Lisbon');
            INSERT INTO "Patients" ("Id", "ClinicId", "Name", "TaxNumber", "Active", "CreatedAt", "Version")
            VALUES ({patient}, {clinic}, 'Legacy patient', {tax}, true, now(), 1);
            """
        );
        if (map)
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "ClinicOrganizations" ("ClinicId", "OrganizationId") VALUES ({clinic}, {organization});
                """
            );
        }
    }

    [PostgresFact]
    public Task Existing_patient_is_backfilled_from_explicit_mapping_without_changing_its_id()
    {
        return WithLegacyDatabase(async db =>
        {
            var org = Guid.NewGuid();
            var patient = Guid.NewGuid();
            await Seed(db, Guid.NewGuid(), org, patient);
            await db.Database.MigrateAsync();
            var row = await db.Patients.SingleAsync();
            Assert.Equal(patient, row.Id);
            Assert.Equal(org, row.OrganizationId);
            Assert.Equal("123456789", row.TaxNumber);
            Assert.False(db.Database.HasPendingModelChanges());
        });
    }

    [PostgresFact]
    public Task Missing_ownership_aborts_without_assigning_a_company_or_losing_a_patient()
    {
        return WithLegacyDatabase(async db =>
        {
            var clinic = Guid.NewGuid();
            await Seed(db, clinic, Guid.NewGuid(), Guid.NewGuid(), false);
            var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.MigrateAsync());
            Assert.Contains("missing ClinicOrganizations", error.MessageText);
            Assert.Equal(
                clinic,
                await db
                    .Database.SqlQueryRaw<Guid>("SELECT \"ClinicId\" AS \"Value\" FROM \"Patients\"")
                    .SingleAsync()
            );
        });
    }

    [PostgresFact]
    public Task Duplicate_normalized_tax_numbers_abort_without_merging_or_deleting_records()
    {
        return WithLegacyDatabase(async db =>
        {
            var org = Guid.NewGuid();
            await Seed(db, Guid.NewGuid(), org, Guid.NewGuid());
            await Seed(db, Guid.NewGuid(), org, Guid.NewGuid(), tax: "123 456 789");
            var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.MigrateAsync());
            Assert.Contains("duplicate normalized tax numbers", error.MessageText);
            Assert.Equal(
                2,
                await db
                    .Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM \"Patients\"")
                    .SingleAsync()
            );
        });
    }
}
