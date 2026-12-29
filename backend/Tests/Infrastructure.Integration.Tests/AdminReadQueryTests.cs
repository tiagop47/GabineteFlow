using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed class UnlimitedLeaderProvisioningTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public async Task ProvisionLeader_succeeds_when_the_legacy_user_limit_is_already_reached()
    {
        await using var db = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
        );
        var repository = new AdminRepository(db);
        var application = new AdminApplicationService(repository, TimeProvider.System);
        var organization = await application.CreateOrganizationAsync(
            "actor",
            new CreateOrganizationRequest("Organização de teste", null, null, "Sede", "Europe/Lisbon"),
            default
        );
        var subscription = await db.Subscriptions.SingleAsync(x => x.OrganizationId == organization.Id);
        subscription.UpdateLimits(1, subscription.GracePeriodDays);
        await db.SaveChangesAsync();

        var establishment = Assert.Single(await repository.ListEstablishmentsAsync(organization.Id, default));
        await application.AssociateUserAsync(
            "actor",
            organization.Id,
            establishment.Id,
            new AssociateUserRequest("existing-user", EstablishmentRole.Reception),
            default
        );

        var accounts = new ClinicAccountService(db, TimeProvider.System);
        await accounts.ProvisionLeaderAsync("actor", organization.Id, "new-leader", default);

        var leader = Assert.Single(await accounts.ListAsync(organization.Id, default));
        Assert.True(leader.IsLeader);
        Assert.Equal("new-leader", leader.UserName);
        Assert.Equal(
            2,
            await repository.CountDistinctActiveUsersInOrganizationAsync(organization.Id, default)
        );
    }
}

public sealed class AdminReadQueryTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public async Task User_access_views_are_filtered_by_organization_and_workspace_in_the_repository()
    {
        await using var db = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
        );
        var repository = new AdminRepository(db);
        var application = new AdminApplicationService(repository, TimeProvider.System);
        var organization = await application.CreateOrganizationAsync(
            "actor",
            new CreateOrganizationRequest("Organização de teste", null, null, "Sede", "Europe/Lisbon", null),
            default
        );
        var accounts = new ClinicAccountService(db, TimeProvider.System);
        await accounts.ProvisionLeaderAsync("actor", organization.Id, "projection-leader", default);
        var user = Assert.Single(await accounts.ListAsync(organization.Id, default));
        var establishment = Assert.Single(await repository.ListEstablishmentsAsync(organization.Id, default));
        await application.AssociateUserAsync(
            "actor",
            organization.Id,
            establishment.Id,
            new AssociateUserRequest(user.UserId, EstablishmentRole.Reception),
            default
        );
        var queries = new AdminReadService(repository);
        var access = Assert.Single(
            await queries.ListUserAccessesAsync(organization.Id, establishment.Id, default)
        );
        Assert.Equal(
            (organization.Id, establishment.Id, user.UserId, EstablishmentRole.Reception),
            (access.OrganizationId, access.EstablishmentId, access.UserId, access.Role)
        );
        Assert.Empty(await queries.ListUserAccessesAsync(Guid.NewGuid(), establishment.Id, default));
        Assert.Empty(await queries.ListUserAccessesAsync(organization.Id, Guid.NewGuid(), default));
        var storedOrganization = await queries.GetOrganizationAsync(organization.Id, default);
        Assert.NotNull(storedOrganization);
        Assert.Equal(organization with { CreatedAt = storedOrganization.CreatedAt }, storedOrganization);
        Assert.InRange(Math.Abs((organization.CreatedAt - storedOrganization.CreatedAt).Ticks), 0, 9);
        Assert.Equal(
            establishment,
            await queries.GetEstablishmentAsync(organization.Id, establishment.Id, default)
        );
        Assert.Null(await queries.GetEstablishmentAsync(Guid.NewGuid(), establishment.Id, default));

        var leaders = new OrganizationLeaderAdministrationService(db, TimeProvider.System);
        var leader = Assert.Single(await leaders.ListAsync(organization.Id, default));
        var stopped = await leaders.SetAsync(
            "actor",
            organization.Id,
            user.UserId,
            new SetLeader(false, leader.Version),
            default
        );
        Assert.NotNull(stopped);
        Assert.False(stopped.Active);
        Assert.Null(
            await leaders.SetAsync(
                "actor",
                organization.Id,
                user.UserId,
                new SetLeader(true, leader.Version),
                default
            )
        );
        var restored = await leaders.SetAsync(
            "actor",
            organization.Id,
            user.UserId,
            new SetLeader(true, stopped.Version),
            default
        );
        Assert.NotNull(restored);
        Assert.True(restored.Active);
        Assert.Equal(
            2,
            await db.CommercialAuditEntries.CountAsync(x =>
                x.TargetId == organization.Id && x.Action == "Organization.LeaderChanged"
            )
        );
    }
}
