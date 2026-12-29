using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Exceptions;
using GabineteFlow.Api.Establishments;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Infrastructure.Integrations;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class InstallationCompanyTests : IAsyncLifetime
{
    private readonly PostgresFixture fixture = new();

    public Task InitializeAsync()
    {
        return fixture.InitializeAsync();
    }

    public Task DisposeAsync()
    {
        return fixture.DisposeAsync();
    }

    private AdminDbContext Database()
    {
        return new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
        );
    }

    // The subscription starts at the creation instant; authorization below reads the system clock,
    // which Windows time sync can step back by about a second. Creating it a minute earlier keeps
    // the access checks stable.
    private static AdminApplicationService Service(AdminDbContext db)
    {
        return new AdminApplicationService(
            new AdminRepository(db),
            new EarlierClock(TimeSpan.FromMinutes(1))
        );
    }

    private static CreateOrganizationRequest Request(string name)
    {
        return new CreateOrganizationRequest(name, null, null, "Sede", "Europe/Lisbon", null);
    }

    [PostgresFact]
    public async Task Concurrent_provisioning_creates_exactly_one_company_and_preserves_the_winner()
    {
        async Task<OrganizationView?> Create(string name)
        {
            await using var db = Database();
            try
            {
                return await Service(db).CreateOrganizationAsync("test", Request(name), default);
            }
            catch (AdminConflictException)
            {
                return null;
            }
        }

        var results = await Task.WhenAll(Create("Cliente A"), Create("Cliente B"));
        var installed = Assert.Single(results, x => x is not null)!;
        await using var verify = Database();
        Assert.Equal(installed.Id, (await verify.Organizations.SingleAsync()).Id);
        Assert.Single(await verify.Establishments.Where(x => x.OrganizationId == installed.Id).ToListAsync());
        Assert.Single(await verify.Subscriptions.Where(x => x.OrganizationId == installed.Id).ToListAsync());
        await Assert.ThrowsAsync<AdminConflictException>(() =>
            Service(verify).CreateOrganizationAsync("test", Request("Outra"), default)
        );
        Assert.Equal(1, await verify.Organizations.CountAsync());
    }

    [PostgresFact]
    public async Task One_company_keeps_multiple_workspaces_and_revalidates_access_after_revocation()
    {
        await using var db = Database();
        var application = Service(db);
        var company = await application.CreateOrganizationAsync("test", Request("Cliente"), default);
        var accounts = new ClinicAccountService(db, TimeProvider.System);
        var leader = await accounts.ProvisionLeaderAsync("test", company.Id, "installation-leader", default);
        var user = (await accounts.ListAsync(company.Id, default)).Single();
        var second = await application.CreateEstablishmentAsync(
            "test",
            company.Id,
            new CreateEstablishmentRequest("Filial", "Europe/Lisbon"),
            default
        );
        var source = new DatabaseEstablishmentAccessService(fixture.Connection, TimeProvider.System);
        Assert.Equal(2, (await source.ListAsync(user.UserId, default)).Count);
        Assert.Equal(
            EstablishmentAccessStatus.SelectionRequired,
            (await source.ResolveContextAsync(user.UserId, null, default)).Status
        );
        var allowed = await source.ResolveContextAsync(user.UserId, second.Id, default);
        Assert.Equal("Leader", allowed.Context?.OrganizationRole);
        Assert.Equal(company.Id, allowed.Context?.OrganizationId);
        Assert.Equal(
            EstablishmentAccessStatus.Forbidden,
            (await source.ResolveContextAsync(user.UserId, Guid.NewGuid(), default)).Status
        );
        var establishment = await db.Establishments.SingleAsync(x => x.Id == second.Id);
        establishment.Deactivate();
        await db.SaveChangesAsync();
        Assert.Equal(
            EstablishmentAccessStatus.Forbidden,
            (await source.ResolveContextAsync(user.UserId, second.Id, default)).Status
        );
        Assert.Single(await source.ListAsync(user.UserId, default));
    }

    [PostgresFact]
    public async Task Old_database_with_multiple_companies_is_refused_without_choosing_or_deleting_data()
    {
        await using var db = Database();
        db.Organizations.AddRange(
            new Organization(Guid.NewGuid(), "Cliente A", null, null, DateTimeOffset.UtcNow),
            new Organization(Guid.NewGuid(), "Cliente B", null, null, DateTimeOffset.UtcNow)
        );
        await db.SaveChangesAsync();
        var source = new DatabaseEstablishmentAccessService(fixture.Connection, TimeProvider.System);
        await Assert.ThrowsAsync<AdminConflictException>(() => source.ListAsync("user", default));
        await Assert.ThrowsAsync<AdminConflictException>(() =>
            source.ResolveContextAsync("user", Guid.NewGuid(), default)
        );
        Assert.Equal(2, await db.Organizations.CountAsync());
    }
}
