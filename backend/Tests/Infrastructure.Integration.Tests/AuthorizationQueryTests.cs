using System.Data.Common;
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
                Reads.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }

    [PostgresFact]
    public async Task Measure_authorization_reads_with_one_and_ten_workspaces()
    {
        var now = TimeProvider.System;
        await using var setup = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
        );
        var provisioner = new AdminApplicationService(new AdminRepository(setup), now);
        var company = await provisioner.CreateOrganizationAsync(
            "query-test",
            new("Clínica de teste", null, null, "Sede", "Europe/Lisbon", null),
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
            await provisioner.CreateEstablishmentAsync(
                "query-test",
                company.Id,
                new($"Gabinete {i}", "Europe/Lisbon"),
                default
            );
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
            new("Suspensão de teste"),
            default
        );
        Assert.Empty(await authorization.ResolveAllAsync(user.UserId, default));
        Assert.Equal(
            EstablishmentAccessStatus.SubscriptionRestricted,
            (await authorization.ResolveContextAsync(user.UserId, first, default)).Status
        );
    }
}
