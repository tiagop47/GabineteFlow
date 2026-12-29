using System.Data.Common;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Application.Dtos;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed class AuthorizationQueryTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private sealed class Counter : DbCommandInterceptor
    {
        public List<string> Reads { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken ct = default
        )
        {
            if (command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
            {
                Reads.Add(command.CommandText);
            }

            return ValueTask.FromResult(result);
        }
    }

    [PostgresFact]
    public async Task Measure_authorization_reads_with_one_and_ten_workspaces()
    {
        // Fixed clock: a backward wall-clock step would otherwise read the new subscription as not started.
        var now = new SteppingClock(DateTimeOffset.UtcNow);
        await using var setup = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
        );
        var provisioner = new AdminApplicationService(new AdminRepository(setup), now);
        var company = await provisioner.CreateOrganizationAsync(
            "query-test",
            new CreateOrganizationRequest("Clínica de teste", null, null, "Sede", "Europe/Lisbon", null),
            default
        );
        var accounts = new ClinicAccountService(setup, now);
        await accounts.ProvisionLeaderAsync("query-test", company.Id, "query-test-leader", default);
        var user = Assert.Single(await accounts.ListAsync(company.Id, default));
        var first = await setup
            .Establishments.Where(x => x.OrganizationId == company.Id)
            .Select(x => x.Id)
            .SingleAsync();
        var count = new Counter();
        await using var reads = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>()
                .UseNpgsql(fixture.Connection)
                .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
                .AddInterceptors(count)
                .Options
        );
        var authorization = new EstablishmentAccessService(new AdminRepository(reads), now);
        Assert.Equal(
            EstablishmentAccessStatus.Authorized,
            (await authorization.ResolveContextAsync(user.UserId, first, default)).Status
        );
        var one = count.Reads.Count;
        for (var i = 1; i < 10; i++)
        {
            await provisioner.CreateEstablishmentAsync(
                "query-test",
                company.Id,
                new CreateEstablishmentRequest($"Gabinete {i}", "Europe/Lisbon"),
                default
            );
        }

        count.Reads.Clear();
        Assert.Equal(
            EstablishmentAccessStatus.Authorized,
            (await authorization.ResolveContextAsync(user.UserId, first, default)).Status
        );
        var ten = count.Reads.Count;
        Assert.Equal(4, one);
        Assert.Equal(4, ten);
        count.Reads.Clear();
        Assert.Equal(10, (await authorization.ResolveAllAsync(user.UserId, default)).Count);
        Assert.Equal(4, count.Reads.Count);
        Assert.DoesNotContain(
            count.Reads,
            sql =>
                sql.Contains("VatNumber", StringComparison.Ordinal)
                || sql.Contains("SuspensionReason", StringComparison.Ordinal)
                || sql.Contains("MaxActiveUsers", StringComparison.Ordinal)
        );
        await provisioner.SuspendSubscriptionAsync(
            "query-test",
            company.Id,
            new SuspendSubscriptionRequest("Suspensão de teste"),
            default
        );
        Assert.Empty(await authorization.ResolveAllAsync(user.UserId, default));
        Assert.Equal(
            EstablishmentAccessStatus.SubscriptionRestricted,
            (await authorization.ResolveContextAsync(user.UserId, first, default)).Status
        );
    }
}

// Own fixture database: an installation holds exactly one company.
public sealed class SubscriptionStartInstantTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    // A subscription created by the Admin starts at the wall-clock "now" of its creation. Integration tests that
    // authorize right afterwards with the system clock fail when Windows time sync steps the clock back
    // (observed: -1.12 s during a push gate), so they use this clock instead.
    // PostgreSQL also keeps only microseconds of the 100 ns .NET ticks; storage truncates, so the same
    // instant still authorizes.
    [PostgresFact]
    public async Task Subscription_start_compares_with_the_service_clock_not_the_wall_clock()
    {
        var clock = new SteppingClock(new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero).AddTicks(7));
        await using var setup = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
        );
        var provisioner = new AdminApplicationService(new AdminRepository(setup), clock);
        var company = await provisioner.CreateOrganizationAsync(
            "instant-test",
            new CreateOrganizationRequest("Clínica do instante", null, null, "Sede", "Europe/Lisbon", null),
            default
        );
        var accounts = new ClinicAccountService(setup, clock);
        await accounts.ProvisionLeaderAsync("instant-test", company.Id, "instant-test-leader", default);
        var user = Assert.Single(await accounts.ListAsync(company.Id, default));
        await using var reads = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
        );
        var authorization = new EstablishmentAccessService(new AdminRepository(reads), clock);

        var sameInstant = await authorization.ResolveContextAsync(user.UserId, null, default);
        Assert.Equal(
            (EstablishmentAccessStatus.Authorized, (string?)null),
            (sameInstant.Status, sameInstant.Reason)
        );

        // The race seen in the gate: the clock steps back between creating and authorizing.
        clock.Now -= TimeSpan.FromSeconds(1.12);
        var steppedBack = await authorization.ResolveContextAsync(user.UserId, null, default);
        Assert.Equal(
            (EstablishmentAccessStatus.SubscriptionRestricted, "SubscriptionNotStarted"),
            (steppedBack.Status, steppedBack.Reason)
        );
    }
}

/// <summary>Deterministic clock for authorization tests; never moves unless the test moves it.</summary>
internal sealed class SteppingClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow()
    {
        return Now;
    }
}
