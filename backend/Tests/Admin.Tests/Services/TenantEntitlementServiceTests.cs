using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Tests.Fakes;
using GabineteFlow.Application.Dtos;
using Moq;

namespace GabineteFlow.Admin.Tests.Services;

public sealed class EstablishmentAccessServiceTests
{
    private readonly DateTimeOffset _now = new(2026, 10, 17, 14, 0, 0, TimeSpan.Zero);
    private readonly TimeProvider _clock;

    public EstablishmentAccessServiceTests()
    {
        var mockClock = new Mock<TimeProvider>();
        mockClock.Setup(c => c.GetUtcNow()).Returns(_now);
        _clock = mockClock.Object;
    }

    [Fact]
    public async Task ResolveContext_WithSingleActiveMembership_AutomaticallyAuthorizes()
    {
        var repo = new InMemoryAdminRepository();
        var service = new EstablishmentAccessService(repo, _clock);

        var org = new Organization(Guid.NewGuid(), "Clinica Central Lda", "Central", "PT123456789", _now);
        var est = new Establishment(Guid.NewGuid(), org.Id, "Sede Lisboa", "Europe/Lisbon", _now);
        var sub = new Subscription(
            Guid.NewGuid(),
            org.Id,
            SubscriptionStatus.Active,
            _now.AddYears(-2),
            _now.AddYears(-1),
            5
        );
        var modCore = new SubscriptionModule(
            Guid.NewGuid(),
            sub.Id,
            "Core",
            ModuleScope.Organization,
            null,
            _now
        );
        var access = new EstablishmentAccess(
            Guid.NewGuid(),
            org.Id,
            est.Id,
            "user-dr-silva",
            EstablishmentRole.Practitioner,
            _now
        );

        repo.Organizations.Add(org);
        repo.Establishments.Add(est);
        repo.Subscriptions.Add(sub);
        repo.SubscriptionModules.Add(modCore);
        repo.EstablishmentAccesses.Add(access);

        var resolution = await service.ResolveContextAsync("user-dr-silva", null, CancellationToken.None);

        Assert.Equal(EstablishmentAccessStatus.Authorized, resolution.Status);
        Assert.NotNull(resolution.Context);
        Assert.Equal(org.Id, resolution.Context.OrganizationId);
        Assert.Equal(est.Id, resolution.Context.EstablishmentId);
        Assert.Equal("user-dr-silva", resolution.Context.UserId);
        Assert.Equal("Practitioner", resolution.Context.UserRole);
        Assert.Contains("Core", resolution.Context.ActiveModules);
    }

    [Theory]
    [InlineData("suspended", "SubscriptionSuspended")]
    [InlineData("cancelled", "SubscriptionCancelled")]
    [InlineData("future", "SubscriptionNotStarted")]
    [InlineData("missing", "SubscriptionMissing")]
    public async Task Restriction_reports_actual_subscription_reason_without_suspending_workspace(
        string scenario,
        string reason
    )
    {
        var repo = new InMemoryAdminRepository();
        var org = new Organization(Guid.NewGuid(), "Company", null, null, _now);
        var est = new Establishment(Guid.NewGuid(), org.Id, "Workspace", "Europe/Lisbon", _now);
        var sub = new Subscription(
            Guid.NewGuid(),
            org.Id,
            SubscriptionStatus.Active,
            scenario == "future" ? _now.AddDays(1) : _now.AddDays(-30),
            _now.AddYears(-1)
        );
        if (scenario == "suspended")
        {
            sub.Suspend("Administrative suspension", _now);
        }

        if (scenario == "cancelled")
        {
            sub.Cancel(_now);
        }

        repo.Organizations.Add(org);
        repo.Establishments.Add(est);
        repo.EstablishmentAccesses.Add(
            new EstablishmentAccess(Guid.NewGuid(), org.Id, est.Id, "user", EstablishmentRole.Admin, _now)
        );
        if (scenario != "missing")
        {
            repo.Subscriptions.Add(sub);
        }

        var result = await new EstablishmentAccessService(repo, _clock).ResolveContextAsync(
            "user",
            est.Id,
            default
        );
        Assert.Equal(EstablishmentAccessStatus.SubscriptionRestricted, result.Status);
        Assert.Equal(reason, result.Reason);
        Assert.True(est.Active);
    }

    [Fact]
    public async Task ResolveContext_WithMultipleActiveMemberships_AndNoExplicitEstablishment_ReturnsSelectionRequired()
    {
        var repo = new InMemoryAdminRepository();
        var service = new EstablishmentAccessService(repo, _clock);

        var org = new Organization(Guid.NewGuid(), "Clinica Central Lda", null, null, _now);
        var est1 = new Establishment(Guid.NewGuid(), org.Id, "Sede Lisboa", "Europe/Lisbon", _now);
        var est2 = new Establishment(Guid.NewGuid(), org.Id, "Filial Porto", "Europe/Lisbon", _now);
        var sub = new Subscription(
            Guid.NewGuid(),
            org.Id,
            SubscriptionStatus.Active,
            _now.AddDays(-10),
            _now.AddDays(20),
            5
        );

        var access1 = new EstablishmentAccess(
            Guid.NewGuid(),
            org.Id,
            est1.Id,
            "user-multiest",
            EstablishmentRole.Admin,
            _now
        );
        var access2 = new EstablishmentAccess(
            Guid.NewGuid(),
            org.Id,
            est2.Id,
            "user-multiest",
            EstablishmentRole.Admin,
            _now
        );

        repo.Organizations.Add(org);
        repo.Establishments.AddRange([est1, est2]);
        repo.Subscriptions.Add(sub);
        repo.EstablishmentAccesses.AddRange([access1, access2]);

        var resolution = await service.ResolveContextAsync("user-multiest", null, CancellationToken.None);

        Assert.Equal(EstablishmentAccessStatus.SelectionRequired, resolution.Status);
        Assert.Null(resolution.Context);
    }

    [Fact]
    public async Task ResolveContext_MultipleInstalledCompanies_RequiresExplicitSeparation()
    {
        var repo = new InMemoryAdminRepository();
        var service = new EstablishmentAccessService(repo, _clock);

        // Org A
        var orgA = new Organization(Guid.NewGuid(), "Org A Lda", null, null, _now);
        var estA = new Establishment(Guid.NewGuid(), orgA.Id, "Est A", "Europe/Lisbon", _now);
        var subA = new Subscription(
            Guid.NewGuid(),
            orgA.Id,
            SubscriptionStatus.Active,
            _now.AddDays(-10),
            _now.AddDays(20),
            5
        );
        var accessA = new EstablishmentAccess(
            Guid.NewGuid(),
            orgA.Id,
            estA.Id,
            "user-org-a",
            EstablishmentRole.Admin,
            _now
        );

        // Org B
        var orgB = new Organization(Guid.NewGuid(), "Org B Lda", null, null, _now);
        var estB = new Establishment(Guid.NewGuid(), orgB.Id, "Est B", "Europe/Lisbon", _now);
        var subB = new Subscription(
            Guid.NewGuid(),
            orgB.Id,
            SubscriptionStatus.Active,
            _now.AddDays(-10),
            _now.AddDays(20),
            5
        );

        repo.Organizations.AddRange([orgA, orgB]);
        repo.Establishments.AddRange([estA, estB]);
        repo.Subscriptions.AddRange([subA, subB]);
        repo.EstablishmentAccesses.Add(accessA);

        // User A attempts to access Est B in Org B
        await Assert.ThrowsAsync<GabineteFlow.Admin.Domain.Exceptions.AdminConflictException>(() =>
            service.ResolveContextAsync("user-org-a", estB.Id, CancellationToken.None)
        );
    }

    [Fact]
    public async Task ResolveContext_WhenSubscriptionIsSuspended_ReturnsSubscriptionRestricted()
    {
        var repo = new InMemoryAdminRepository();
        var service = new EstablishmentAccessService(repo, _clock);

        var org = new Organization(Guid.NewGuid(), "Clinica Central Lda", null, null, _now);
        var est = new Establishment(Guid.NewGuid(), org.Id, "Sede Lisboa", "Europe/Lisbon", _now);
        var sub = new Subscription(
            Guid.NewGuid(),
            org.Id,
            SubscriptionStatus.Active,
            _now.AddDays(-10),
            _now.AddDays(20),
            5
        );
        sub.Suspend("Suspensão comercial", _now);
        var access = new EstablishmentAccess(
            Guid.NewGuid(),
            org.Id,
            est.Id,
            "user-silva",
            EstablishmentRole.Reception,
            _now
        );

        repo.Organizations.Add(org);
        repo.Establishments.Add(est);
        repo.Subscriptions.Add(sub);
        repo.EstablishmentAccesses.Add(access);

        var resolution = await service.ResolveContextAsync("user-silva", est.Id, CancellationToken.None);

        Assert.Equal(EstablishmentAccessStatus.SubscriptionRestricted, resolution.Status);
        Assert.Null(resolution.Context);
    }

    [Theory]
    [InlineData("Communications")]
    [InlineData("SmartScheduling")]
    public async Task ResolveContext_OrganizationModulesApplyToAllItsWorkspaces(string moduleCode)
    {
        var repo = new InMemoryAdminRepository();
        var service = new EstablishmentAccessService(repo, _clock);

        var org = new Organization(Guid.NewGuid(), "Clinica Norte Lda", null, null, _now);
        var est1 = new Establishment(Guid.NewGuid(), org.Id, "Clinica Porto", "Europe/Lisbon", _now);
        var est2 = new Establishment(Guid.NewGuid(), org.Id, "Clinica Braga", "Europe/Lisbon", _now);
        var sub = new Subscription(
            Guid.NewGuid(),
            org.Id,
            SubscriptionStatus.Active,
            _now.AddDays(-10),
            _now.AddDays(20),
            5
        );

        // Core is global to organization
        var modCore = new SubscriptionModule(
            Guid.NewGuid(),
            sub.Id,
            "Core",
            ModuleScope.Organization,
            null,
            _now
        );
        // Communications belongs to the company and applies to every internal workspace.
        var modComm = new SubscriptionModule(
            Guid.NewGuid(),
            sub.Id,
            moduleCode,
            ModuleScope.Organization,
            null,
            _now
        );

        var access1 = new EstablishmentAccess(
            Guid.NewGuid(),
            org.Id,
            est1.Id,
            "user-porto",
            EstablishmentRole.Admin,
            _now
        );
        var access2 = new EstablishmentAccess(
            Guid.NewGuid(),
            org.Id,
            est2.Id,
            "user-braga",
            EstablishmentRole.Admin,
            _now
        );

        repo.Organizations.Add(org);
        repo.Establishments.AddRange([est1, est2]);
        repo.Subscriptions.Add(sub);
        repo.SubscriptionModules.AddRange([modCore, modComm]);
        repo.EstablishmentAccesses.AddRange([access1, access2]);

        var resPorto = await service.ResolveContextAsync("user-porto", est1.Id, CancellationToken.None);
        var resBraga = await service.ResolveContextAsync("user-braga", est2.Id, CancellationToken.None);

        Assert.Equal(EstablishmentAccessStatus.Authorized, resPorto.Status);
        Assert.Contains("Core", resPorto.Context!.ActiveModules);
        Assert.Contains(moduleCode, resPorto.Context!.ActiveModules);

        Assert.Equal(EstablishmentAccessStatus.Authorized, resBraga.Status);
        Assert.Contains("Core", resBraga.Context!.ActiveModules);
        Assert.Contains(moduleCode, resBraga.Context!.ActiveModules);

        await new AdminApplicationService(repo, _clock).RevokeModuleAsync(
            "operator",
            org.Id,
            moduleCode,
            null,
            default
        );
        foreach (var (user, workspace) in new[] { ("user-porto", est1.Id), ("user-braga", est2.Id) })
        {
            var revoked = await service.ResolveContextAsync(user, workspace, default);
            Assert.Equal(EstablishmentAccessStatus.Authorized, revoked.Status);
            Assert.Contains("Core", revoked.Context!.ActiveModules);
            Assert.DoesNotContain(moduleCode, revoked.Context.ActiveModules);
        }

        Assert.Contains(repo.SubscriptionModules, module => module.Id == modComm.Id && !module.Active);
    }

    [Fact]
    public async Task ResolveContext_WhenOrganizationIsSuspended_ReturnsForbidden()
    {
        var repo = new InMemoryAdminRepository();
        var service = new EstablishmentAccessService(repo, _clock);

        var org = new Organization(Guid.NewGuid(), "Clinica Suspensa Lda", null, null, _now);
        org.Suspend(); // Org status becomes Suspended
        var est = new Establishment(Guid.NewGuid(), org.Id, "Sede", "Europe/Lisbon", _now);
        var sub = new Subscription(
            Guid.NewGuid(),
            org.Id,
            SubscriptionStatus.Active,
            _now.AddDays(-10),
            _now.AddDays(20),
            5
        );
        var access = new EstablishmentAccess(
            Guid.NewGuid(),
            org.Id,
            est.Id,
            "user-test",
            EstablishmentRole.Admin,
            _now
        );

        repo.Organizations.Add(org);
        repo.Establishments.Add(est);
        repo.Subscriptions.Add(sub);
        repo.EstablishmentAccesses.Add(access);

        var resolution = await service.ResolveContextAsync("user-test", est.Id, CancellationToken.None);

        Assert.Equal(EstablishmentAccessStatus.Forbidden, resolution.Status);
        Assert.Null(resolution.Context);
    }

    [Fact]
    public async Task ResolveContext_WhenEstablishmentIsInactive_ReturnsForbidden()
    {
        var repo = new InMemoryAdminRepository();
        var service = new EstablishmentAccessService(repo, _clock);

        var org = new Organization(Guid.NewGuid(), "Clinica Ativa Lda", null, null, _now);
        var est = new Establishment(Guid.NewGuid(), org.Id, "Filial Encerrada", "Europe/Lisbon", _now);
        est.Deactivate(); // Inactive establishment
        var sub = new Subscription(
            Guid.NewGuid(),
            org.Id,
            SubscriptionStatus.Active,
            _now.AddDays(-10),
            _now.AddDays(20),
            5
        );
        var access = new EstablishmentAccess(
            Guid.NewGuid(),
            org.Id,
            est.Id,
            "user-test",
            EstablishmentRole.Admin,
            _now
        );

        repo.Organizations.Add(org);
        repo.Establishments.Add(est);
        repo.Subscriptions.Add(sub);
        repo.EstablishmentAccesses.Add(access);

        var resolution = await service.ResolveContextAsync("user-test", est.Id, CancellationToken.None);

        Assert.Equal(EstablishmentAccessStatus.Forbidden, resolution.Status);
        Assert.Null(resolution.Context);
    }

    [Fact]
    public async Task ResolveContext_WhenUserAccessIsRevoked_ReturnsForbidden()
    {
        var repo = new InMemoryAdminRepository();
        var service = new EstablishmentAccessService(repo, _clock);

        var org = new Organization(Guid.NewGuid(), "Clinica Ativa Lda", null, null, _now);
        var est = new Establishment(Guid.NewGuid(), org.Id, "Sede", "Europe/Lisbon", _now);
        var sub = new Subscription(
            Guid.NewGuid(),
            org.Id,
            SubscriptionStatus.Active,
            _now.AddDays(-10),
            _now.AddDays(20),
            5
        );
        var access = new EstablishmentAccess(
            Guid.NewGuid(),
            org.Id,
            est.Id,
            "user-demitido",
            EstablishmentRole.Reception,
            _now
        );
        access.Revoke(); // Revoked access

        repo.Organizations.Add(org);
        repo.Establishments.Add(est);
        repo.Subscriptions.Add(sub);
        repo.EstablishmentAccesses.Add(access);

        var resolution = await service.ResolveContextAsync("user-demitido", est.Id, CancellationToken.None);

        Assert.Equal(EstablishmentAccessStatus.Forbidden, resolution.Status);
        Assert.Null(resolution.Context);
    }
}
