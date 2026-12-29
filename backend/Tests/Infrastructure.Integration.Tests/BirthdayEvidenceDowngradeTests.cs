using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed class BirthdayEvidenceDowngradeTests
{
    private const string Previous = "20261211014609_PersistDomainStateAndUniqueness";

    // Statuses: 0 pending, 1 processing, 3 failed, 4 accepted.
    [PostgresTheory]
    [InlineData(0, null)]
    [InlineData(1, false)]
    [InlineData(3, false)]
    public Task Downgrade_is_refused_while_a_submitted_birthday_could_be_sent_again(
        int status,
        bool? submissionStarted
    )
    {
        return WithBirthday(
            status,
            submissionStarted,
            true,
            async db =>
            {
                var error = await Assert.ThrowsAsync<PostgresException>(() =>
                    db.GetService<IMigrator>().MigrateAsync(Previous)
                );

                Assert.Contains("Cannot downgrade", error.MessageText);
                // Later migrations are already reverted here: read only the column that must survive.
                var evidence = await db.Set<OutboxMessage>()
                    .Select(x => x.AnySubmissionStarted)
                    .SingleAsync();
                Assert.True(evidence);
            }
        );
    }

    [PostgresTheory]
    [InlineData(3, false, false)]
    [InlineData(3, true, true)]
    [InlineData(4, true, true)]
    public Task Downgrade_proceeds_when_no_birthday_would_become_eligible(
        int status,
        bool submissionStarted,
        bool anySubmissionStarted
    )
    {
        return WithBirthday(
            status,
            submissionStarted,
            anySubmissionStarted,
            async db =>
            {
                await db.GetService<IMigrator>().MigrateAsync(Previous);

                Assert.DoesNotContain(
                    "20261212023343_BirthdaySubmissionEvidence",
                    await db.Database.GetAppliedMigrationsAsync()
                );
            }
        );
    }

    private static async Task WithBirthday(
        int status,
        bool? submissionStarted,
        bool anySubmissionStarted,
        Func<ApplicationDbContext, Task> check
    )
    {
        var database = "gabineteflow_test_bday_evid_" + Guid.NewGuid().ToString("N");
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
            await db.Database.MigrateAsync();
            await StoreBirthday(db, (OutboxMessageStatus)status, submissionStarted, anySubmissionStarted);
            await check(db);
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

    private static async Task StoreBirthday(
        ApplicationDbContext db,
        OutboxMessageStatus status,
        bool? submissionStarted,
        bool anySubmissionStarted
    )
    {
        var organization = Guid.NewGuid();
        var clinic = new Clinic(Guid.NewGuid(), "Downgrade fixture");
        db.Clinics.Add(clinic);
        db.ClinicOrganizations.Add(new ClinicOrganization(clinic.Id, organization));
        var message = OutboxMessage.Create(
            clinic.Id,
            organization,
            "sms",
            "+351900000000",
            null,
            null,
            "Fixture only",
            Guid.NewGuid().ToString(),
            BirthdaySchedule.MessageType
        );
        var entry = db.Set<OutboxMessage>().Add(message);
        entry.Property(x => x.Status).CurrentValue = status;
        entry.Property(x => x.SubmissionStarted).CurrentValue = submissionStarted;
        entry.Property(x => x.AnySubmissionStarted).CurrentValue = anySubmissionStarted;
        await db.SaveChangesAsync();
    }
}
