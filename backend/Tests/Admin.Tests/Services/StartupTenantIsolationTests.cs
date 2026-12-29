using GabineteFlow.Admin.Api;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Admin.Tests.Services;

public sealed class AdminPostgresFactAttribute : FactAttribute
{
    public AdminPostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(TestPostgres.ConnectionString))
        {
            Skip = "Configure GABINETEFLOW_TEST_POSTGRES for a disposable database test.";
        }
    }
}

public sealed class StartupTenantIsolationTests
{
    [AdminPostgresFact]
    public async Task Startup_preserves_distinct_companies_memberships_and_commercial_state_in_real_database()
    {
        var server = TestPostgres.ConnectionString!;
        var database = "gabineteflow_test_adm_start_" + Guid.NewGuid().ToString("N");
        var connection = new NpgsqlConnectionStringBuilder(server)
        {
            Database = database,
            Pooling = false,
        }.ConnectionString;
        var created = false;
        try
        {
            await using (var root = new NpgsqlConnection(server))
            {
                await root.OpenAsync();
                await using var command = new NpgsqlCommand($"CREATE DATABASE \"{database}\"", root);
                await command.ExecuteNonQueryAsync();
                created = true;
            }

            await using var db = new AdminDbContext(
                new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(connection).Options
            );
            await db.Database.MigrateAsync();
            var now = DateTimeOffset.UtcNow;
            var first = new Organization(Guid.NewGuid(), "Company A", null, null, now.AddDays(-2));
            var second = new Organization(Guid.NewGuid(), "Company B", null, null, now.AddDays(-1));
            var workspaceA = new Establishment(Guid.NewGuid(), first.Id, "Workspace A", "Europe/Lisbon", now);
            var workspaceB = new Establishment(
                Guid.NewGuid(),
                second.Id,
                "Workspace B",
                "Europe/Lisbon",
                now
            );
            db.AddRange(
                first,
                second,
                workspaceA,
                workspaceB,
                new Subscription(
                    Guid.NewGuid(),
                    first.Id,
                    SubscriptionStatus.Active,
                    now.AddDays(-1),
                    now.AddDays(30)
                ),
                new Subscription(
                    Guid.NewGuid(),
                    second.Id,
                    SubscriptionStatus.Trial,
                    now.AddDays(-1),
                    now.AddDays(30)
                ),
                new EstablishmentAccess(
                    Guid.NewGuid(),
                    first.Id,
                    workspaceA.Id,
                    "account-a",
                    EstablishmentRole.Admin,
                    now
                ),
                new EstablishmentAccess(
                    Guid.NewGuid(),
                    second.Id,
                    workspaceB.Id,
                    "account-b",
                    EstablishmentRole.Admin,
                    now
                )
            );
            await db.SaveChangesAsync();
            await AdminDevelopmentStartup.SyncAndSeedAsync(db);
            db.ChangeTracker.Clear();
            Assert.Equal(2, await db.Organizations.CountAsync());
            Assert.Equal(2, await db.EstablishmentAccesses.CountAsync());
            Assert.Equal(
                first.Id,
                (await db.Establishments.SingleAsync(x => x.Id == workspaceA.Id)).OrganizationId
            );
            Assert.Equal(
                second.Id,
                (await db.Establishments.SingleAsync(x => x.Id == workspaceB.Id)).OrganizationId
            );
            Assert.Equal(
                SubscriptionStatus.Trial,
                (await db.Subscriptions.SingleAsync(x => x.OrganizationId == second.Id)).Status
            );
            Assert.Empty(await db.OrganizationLeaders.ToListAsync());
            Assert.Empty(await db.IntegrationConnections.ToListAsync());
        }
        finally
        {
            if (created && database.StartsWith("gabineteflow_test_adm_start_", StringComparison.Ordinal))
            {
                await using var root = new NpgsqlConnection(server);
                await root.OpenAsync();
                await using var command = new NpgsqlCommand(
                    $"DROP DATABASE \"{database}\" WITH (FORCE)",
                    root
                );
                await command.ExecuteNonQueryAsync();
            }
        }
    }
}
