using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Domain.Exceptions;
using GabineteFlow.Admin.Tests.Fakes;
using GabineteFlow.Domain.Commercial;
using Moq;

namespace GabineteFlow.Admin.Tests.Services;

public sealed class AdminApplicationServiceTests
{
    private readonly DateTimeOffset _now = new(2026, 10, 17, 14, 0, 0, TimeSpan.Zero);
    private readonly TimeProvider _clock;

    public AdminApplicationServiceTests()
    {
        var mockClock = new Mock<TimeProvider>();
        mockClock.Setup(c => c.GetUtcNow()).Returns(_now);
        _clock = mockClock.Object;
    }

    [Fact]
    public async Task CreateOrganization_AtomicallyProvisionsEstablishment_Subscription_AndOperationalClinic()
    {
        var repo = new InMemoryAdminRepository();
        var service = new AdminApplicationService(repo, _clock);

        var request = new CreateOrganizationRequest(
            "Clinica Medica Vale Lda",
            "Clinica do Vale",
            "PT987654321",
            "Sede Central",
            "Europe/Lisbon",
            0
        );

        var view = await service.CreateOrganizationAsync("admin-root", request, CancellationToken.None);

        Assert.NotEqual(Guid.Empty, view.Id);
        Assert.Equal("Clinica Medica Vale Lda", view.LegalName);

        // Verify establishment exists in admin schema
        var establishments = await repo.ListEstablishmentsAsync(view.Id, CancellationToken.None);
        Assert.Single(establishments);
        var est = establishments[0];
        Assert.Equal("Sede Central", est.Name);

        // Verify operational Clinic was created with the EXACT SAME ID
        var clinic = repo.OperationalClinics.FirstOrDefault(c => c.Id == est.Id);
        Assert.NotNull(clinic);
        Assert.Equal(est.Id, clinic.Id);
        Assert.Equal("Sede Central", clinic.Name);

        // Verify Subscription and Core module
        var sub = await repo.GetSubscriptionByOrganizationAsync(view.Id, CancellationToken.None);
        Assert.NotNull(sub);
        Assert.Equal(SubscriptionStatus.Active, sub.Status);

        var modules = await repo.ListModulesAsync(sub.Id, CancellationToken.None);
        Assert.Contains(modules, m => m.ModuleCode == "Core" && m.Active);
        Assert.DoesNotContain(modules, m => m.ModuleCode == "SmartScheduling");
    }

    [Fact]
    public async Task AssociateUser_Creates_And_Restores_Access_Above_Legacy_Limit()
    {
        var repo = new InMemoryAdminRepository();
        var service = new AdminApplicationService(repo, _clock);

        var org = new Organization(Guid.NewGuid(), "Clinica Alpha Lda", null, null, _now);
        var est = new Establishment(Guid.NewGuid(), org.Id, "Sede Alpha", "Europe/Lisbon", _now);
        var sub = new Subscription(
            Guid.NewGuid(),
            org.Id,
            SubscriptionStatus.Active,
            _now.AddDays(-5),
            _now.AddDays(25),
            2
        );

        repo.Organizations.Add(org);
        repo.Establishments.Add(est);
        repo.Subscriptions.Add(sub);

        await service.AssociateUserAsync(
            "admin-root",
            org.Id,
            est.Id,
            new AssociateUserRequest("user-1", EstablishmentRole.Admin),
            CancellationToken.None
        );

        await service.AssociateUserAsync(
            "admin-root",
            org.Id,
            est.Id,
            new AssociateUserRequest("user-2", EstablishmentRole.Reception),
            CancellationToken.None
        );

        var request = new AssociateUserRequest("user-3", EstablishmentRole.Practitioner);
        var created = await service.AssociateUserAsync("admin-root", org.Id, est.Id, request, default);
        Assert.True(created.Active);
        await service.RevokeUserAccessAsync("admin-root", org.Id, est.Id, request.UserId, default);

        var reactivated = await service.AssociateUserAsync("admin-root", org.Id, est.Id, request, default);
        Assert.Equal(created.Id, reactivated.Id);
        Assert.True(reactivated.Active);
        Assert.Equal(3, await repo.CountDistinctActiveUsersInOrganizationAsync(org.Id, default));

        repo.SubscriptionModules.Add(
            new SubscriptionModule(
                Guid.NewGuid(),
                sub.Id,
                ModuleCatalog.XdSync,
                ModuleScope.Organization,
                null,
                _now
            )
        );
        var metrics = await service.GetPlatformMetricsAsync(default);
        var usage = Assert.Single(metrics.OrganizationsUsage);
        Assert.Equal(3, usage.ActiveUsersCount);
        Assert.True(usage.HasXdModule);
    }

    [Fact]
    public async Task AssociateUser_SameUserInMultipleEstablishments_CountsAsSingleActiveUser()
    {
        var repo = new InMemoryAdminRepository();
        var service = new AdminApplicationService(repo, _clock);

        var org = new Organization(Guid.NewGuid(), "Clinica Multi Lda", null, null, _now);
        var est1 = new Establishment(Guid.NewGuid(), org.Id, "Unidade 1", "Europe/Lisbon", _now);
        var est2 = new Establishment(Guid.NewGuid(), org.Id, "Unidade 2", "Europe/Lisbon", _now);
        var sub = new Subscription(
            Guid.NewGuid(),
            org.Id,
            SubscriptionStatus.Active,
            _now.AddDays(-5),
            _now.AddDays(25),
            2
        );

        repo.Organizations.Add(org);
        repo.Establishments.AddRange([est1, est2]);
        repo.Subscriptions.Add(sub);

        // Associar user-1 à Unidade 1
        await service.AssociateUserAsync(
            "admin-root",
            org.Id,
            est1.Id,
            new AssociateUserRequest("user-1", EstablishmentRole.Admin),
            CancellationToken.None
        );

        // Associar o MESMO user-1 à Unidade 2: deve contar como 1 utilizador ativo apenas!
        await service.AssociateUserAsync(
            "admin-root",
            org.Id,
            est2.Id,
            new AssociateUserRequest("user-1", EstablishmentRole.Practitioner),
            CancellationToken.None
        );

        var distinctUsersCount = await repo.CountDistinctActiveUsersInOrganizationAsync(
            org.Id,
            CancellationToken.None
        );
        Assert.Equal(1, distinctUsersCount);

        var user2Access = await service.AssociateUserAsync(
            "admin-root",
            org.Id,
            est1.Id,
            new AssociateUserRequest("user-2", EstablishmentRole.Reception),
            CancellationToken.None
        );
        Assert.NotNull(user2Access);

        var finalDistinctUsers = await repo.CountDistinctActiveUsersInOrganizationAsync(
            org.Id,
            CancellationToken.None
        );
        Assert.Equal(2, finalDistinctUsers);
    }

    [Fact]
    public async Task SuspendAndReactivateSubscription_UpdatesStateAndAuditEntries()
    {
        var repo = new InMemoryAdminRepository();
        var service = new AdminApplicationService(repo, _clock);

        var org = new Organization(Guid.NewGuid(), "Clinica Beta Lda", null, null, _now);
        var est = new Establishment(Guid.NewGuid(), org.Id, "Sede Beta", "Europe/Lisbon", _now);
        var sub = new Subscription(
            Guid.NewGuid(),
            org.Id,
            SubscriptionStatus.Active,
            _now.AddDays(-10),
            _now.AddDays(20),
            5
        );

        repo.Organizations.Add(org);
        repo.Establishments.Add(est);
        repo.Subscriptions.Add(sub);

        // Suspensão
        await service.SuspendSubscriptionAsync(
            "admin-root",
            org.Id,
            new SuspendSubscriptionRequest("Falta de pagamento"),
            CancellationToken.None
        );
        var suspendedSub = await repo.GetSubscriptionByOrganizationAsync(org.Id, CancellationToken.None);
        Assert.Equal(SubscriptionStatus.Suspended, suspendedSub!.Status);
        Assert.Equal("Falta de pagamento", suspendedSub.SuspensionReason);

        // Reativação
        var newEnd = _now.AddMonths(2);
        await service.ReactivateSubscriptionAsync("admin-root", org.Id, newEnd, CancellationToken.None);
        var reactivatedSub = await repo.GetSubscriptionByOrganizationAsync(org.Id, CancellationToken.None);
        Assert.Equal(SubscriptionStatus.Active, reactivatedSub!.Status);
        Assert.Null(reactivatedSub.SuspensionReason);
        Assert.Equal(newEnd, reactivatedSub.CurrentPeriodEnd);

        // Verificar registos de auditoria comercial
        var audits = await repo.ListAuditEntriesAsync(null, 10, CancellationToken.None);
        Assert.Contains(audits, a => a.Action == "Subscription.Suspended");
        Assert.Contains(audits, a => a.Action == "Subscription.Reactivated");
    }

    [Fact]
    public async Task AssociateUser_Reactivation_WritesPreciseAuditEntries()
    {
        var repo = new InMemoryAdminRepository();
        var service = new AdminApplicationService(repo, _clock);

        var org = new Organization(Guid.NewGuid(), "Clinica Gamma Lda", null, null, _now);
        var est = new Establishment(Guid.NewGuid(), org.Id, "Sede Gamma", "Europe/Lisbon", _now);
        var sub = new Subscription(
            Guid.NewGuid(),
            org.Id,
            SubscriptionStatus.Active,
            _now.AddDays(-5),
            _now.AddDays(25),
            2
        );

        repo.Organizations.Add(org);
        repo.Establishments.Add(est);
        repo.Subscriptions.Add(sub);

        var created = await service.AssociateUserAsync(
            "admin-root",
            org.Id,
            est.Id,
            new AssociateUserRequest("user-1", EstablishmentRole.Admin),
            CancellationToken.None
        );
        await service.RevokeUserAccessAsync("admin-root", org.Id, est.Id, "user-1", CancellationToken.None);

        var reactivated = await service.AssociateUserAsync(
            "admin-root",
            org.Id,
            est.Id,
            new AssociateUserRequest("user-1", EstablishmentRole.Practitioner),
            CancellationToken.None
        );
        Assert.Equal(created.Id, reactivated.Id);
        Assert.True(reactivated.Active);
        Assert.Equal(EstablishmentRole.Practitioner, reactivated.Role);

        var audits = await repo.ListAuditEntriesAsync(created.Id, 10, CancellationToken.None);
        var reactivation = Assert.Single(audits, a => a.Action == "UserAccess.Reactivated");
        Assert.Equal("admin-root", reactivation.ActorId);
        Assert.Equal("EstablishmentAccess", reactivation.TargetType);
        Assert.Equal(created.Id, reactivation.TargetId);
        Assert.Equal("UserId=user-1,Role=Practitioner", reactivation.Details);

        var roleChange = Assert.Single(audits, a => a.Action == "UserAccess.RoleChanged");
        Assert.Equal("admin-root", roleChange.ActorId);
        Assert.Equal("EstablishmentAccess", roleChange.TargetType);
        Assert.Equal(created.Id, roleChange.TargetId);
        Assert.Equal("UserId=user-1,OldRole=Admin,NewRole=Practitioner", roleChange.Details);
    }

    [Fact]
    public async Task AssociateUser_ActiveRoleChange_WritesRoleChangeAuditOnly()
    {
        var repo = new InMemoryAdminRepository();
        var service = new AdminApplicationService(repo, _clock);

        var org = new Organization(Guid.NewGuid(), "Clinica Delta Lda", null, null, _now);
        var est = new Establishment(Guid.NewGuid(), org.Id, "Sede Delta", "Europe/Lisbon", _now);
        var sub = new Subscription(
            Guid.NewGuid(),
            org.Id,
            SubscriptionStatus.Active,
            _now.AddDays(-5),
            _now.AddDays(25),
            2
        );

        repo.Organizations.Add(org);
        repo.Establishments.Add(est);
        repo.Subscriptions.Add(sub);

        var created = await service.AssociateUserAsync(
            "admin-root",
            org.Id,
            est.Id,
            new AssociateUserRequest("user-1", EstablishmentRole.Admin),
            CancellationToken.None
        );

        var updated = await service.AssociateUserAsync(
            "admin-root",
            org.Id,
            est.Id,
            new AssociateUserRequest("user-1", EstablishmentRole.Reception),
            CancellationToken.None
        );
        Assert.Equal(created.Id, updated.Id);
        Assert.True(updated.Active);
        Assert.Equal(EstablishmentRole.Reception, updated.Role);

        var audits = await repo.ListAuditEntriesAsync(created.Id, 10, CancellationToken.None);
        var roleChange = Assert.Single(audits, a => a.Action == "UserAccess.RoleChanged");
        Assert.Equal("admin-root", roleChange.ActorId);
        Assert.Equal("EstablishmentAccess", roleChange.TargetType);
        Assert.Equal(created.Id, roleChange.TargetId);
        Assert.Equal("UserId=user-1,OldRole=Admin,NewRole=Reception", roleChange.Details);
        Assert.DoesNotContain(audits, a => a.Action == "UserAccess.Reactivated");
    }
}
