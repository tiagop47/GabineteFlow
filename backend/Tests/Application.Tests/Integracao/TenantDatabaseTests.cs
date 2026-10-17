using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Api.Tenancy;
using GabineteFlow.Application.Dtos;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Application.Tests.Integracao;

// Opt-in PostgreSQL acceptance test. Uses a generated, disposable database, never the supplied database.
// EnsureCreated checks runtime mapping and queries; this is not a commercial-migration test.
public sealed class TenantDatabaseTests
{
    [PostgresFact]
    public async Task Separate_database_contexts_observe_revocation_and_keep_organizations_isolated()
    {
        var server = Environment.GetEnvironmentVariable("GABINETEFLOW_TEST_POSTGRES")!;
        var database = "gabineteflow_tenant_test_" + Guid.NewGuid().ToString("N");
        var created = false;
        var connectionString = new NpgsqlConnectionStringBuilder(server) { Database = database, Pooling = false }.ConnectionString;
        try
        {
            await using (var admin = new NpgsqlConnection(server))
            {
                await admin.OpenAsync();
                await using var command = new NpgsqlCommand($"CREATE DATABASE \"{database}\"", admin);
                await command.ExecuteNonQueryAsync();
                created = true;
            }
            var options = new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(connectionString).Options;
            var now = DateTimeOffset.UtcNow;
            var orgA = new Organization(Guid.NewGuid(), "Test A", null, null, now);
            var orgB = new Organization(Guid.NewGuid(), "Test B", null, null, now);
            var establishmentA = new Establishment(Guid.NewGuid(), orgA.Id, "Unit A", "Europe/Lisbon", now);
            var establishmentB = new Establishment(Guid.NewGuid(), orgB.Id, "Unit B", "Europe/Lisbon", now);
            var subA = new Subscription(Guid.NewGuid(), orgA.Id, SubscriptionStatus.Active, now.AddDays(-1), now.AddDays(1));
            var subB = new Subscription(Guid.NewGuid(), orgB.Id, SubscriptionStatus.Active, now.AddDays(-1), now.AddDays(1));
            var accessA = new EstablishmentAccess(Guid.NewGuid(), orgA.Id, establishmentA.Id, "user-a", EstablishmentRole.Reception, now);
            await using (var seed = new AdminDbContext(options))
            {
                await seed.Database.EnsureCreatedAsync();
                seed.AddRange(orgA, orgB, establishmentA, establishmentB, subA, subB, accessA,
                    new EstablishmentAccess(Guid.NewGuid(), orgB.Id, establishmentB.Id, "user-b", EstablishmentRole.Admin, now),
                    new SubscriptionModule(Guid.NewGuid(), subA.Id, "Core", ModuleScope.Organization, null, now),
                    new SubscriptionModule(Guid.NewGuid(), subB.Id, "Core", ModuleScope.Organization, null, now));
                await seed.SaveChangesAsync();
            }
            var provider = new DatabaseTenantEntitlementService(connectionString, TimeProvider.System);
            var directory = await provider.ListAsync("user-a", default);
            Assert.Equal(establishmentA.Id, Assert.Single(directory).Id);
            Assert.Equal(TenantResolutionStatus.Forbidden,
                (await provider.ResolveContextAsync("user-a", establishmentB.Id, default)).Status);
            var authorized = await provider.ResolveContextAsync("user-a", null, default);
            Assert.Equal(TenantResolutionStatus.Authorized, authorized.Status);
            Assert.Equal(orgA.Id, authorized.Context!.OrganizationId);

            await using (var writer = new AdminDbContext(options))
            {
                var subscription = await writer.Subscriptions.SingleAsync(x => x.Id == subA.Id);
                subscription.Suspend("Acceptance test", now);
                await writer.SaveChangesAsync();
            }
            Assert.Equal(TenantResolutionStatus.SubscriptionRestricted,
                (await provider.ResolveContextAsync("user-a", establishmentA.Id, default)).Status);
            Assert.Equal(TenantResolutionStatus.Authorized,
                (await provider.ResolveContextAsync("user-b", establishmentB.Id, default)).Status);

            await using (var writer = new AdminDbContext(options))
            {
                var subscription = await writer.Subscriptions.SingleAsync(x => x.Id == subA.Id);
                subscription.Reactivate();
                await writer.SaveChangesAsync();
            }
            Assert.Equal(TenantResolutionStatus.Authorized,
                (await provider.ResolveContextAsync("user-a", establishmentA.Id, default)).Status);
            await using (var writer = new AdminDbContext(options))
            {
                var access = await writer.EstablishmentAccesses.SingleAsync(x => x.Id == accessA.Id);
                access.Revoke();
                await writer.SaveChangesAsync();
            }
            Assert.Equal(TenantResolutionStatus.Forbidden,
                (await provider.ResolveContextAsync("user-a", establishmentA.Id, default)).Status);
            Assert.Empty(await provider.ListAsync("user-a", default));
        }
        finally
        {
            if (created)
            {
                await using var admin = new NpgsqlConnection(server);
                await admin.OpenAsync();
                // Name is generated above, never obtained from configuration or user data.
                await using var command = new NpgsqlCommand($"DROP DATABASE \"{database}\" WITH (FORCE)", admin);
                await command.ExecuteNonQueryAsync();
            }
        }
    }
}
