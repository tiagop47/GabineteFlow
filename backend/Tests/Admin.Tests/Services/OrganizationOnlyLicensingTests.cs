using GabineteFlow.Admin.Api;
using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace GabineteFlow.Admin.Tests.Services;

public sealed class OrganizationOnlyLicensingTests
{
    [Theory]
    [InlineData(ModuleScope.Establishment, false, "Reports")]
    [InlineData(ModuleScope.Establishment, true, "Reports")]
    [InlineData(ModuleScope.Organization, true, "Reports")]
    [InlineData(ModuleScope.Establishment, false, "SmartScheduling")]
    [InlineData(ModuleScope.Establishment, true, "SmartScheduling")]
    [InlineData(ModuleScope.Organization, true, "SmartScheduling")]
    public async Task Workspace_licensing_is_rejected_in_domain_and_service_before_any_write(
        ModuleScope scope,
        bool supplyWorkspace,
        string moduleCode
    )
    {
        Guid? workspace = supplyWorkspace ? Guid.NewGuid() : null;
        Assert.Throws<AdminDomainException>(() =>
            new SubscriptionModule(
                Guid.NewGuid(),
                Guid.NewGuid(),
                moduleCode,
                scope,
                workspace,
                DateTimeOffset.UtcNow
            )
        );
        var repository = new Mock<IAdminRepository>(MockBehavior.Strict);
        var service = new AdminApplicationService(repository.Object, TimeProvider.System);
        await Assert.ThrowsAsync<AdminDomainException>(() =>
            service.AssignModuleAsync(
                "operator",
                Guid.NewGuid(),
                new AssignModuleRequest(moduleCode, scope, workspace),
                default
            )
        );
        repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Development_startup_never_creates_companies_or_grants_cross_company_access()
    {
        await using var db = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>()
                .UseNpgsql("Host=unused;Database=unused;Username=unused")
                .Options
        );
        db.OperationalClinics.Add(
            new OperationalClinic(Guid.NewGuid(), "Internal workspace", "Europe/Lisbon")
        );
        await AdminDevelopmentStartup.SyncAndSeedAsync(db);
        Assert.Empty(db.Organizations.Local);
        Assert.Empty(db.Subscriptions.Local);
        Assert.Empty(db.EstablishmentAccesses.Local);
        Assert.Empty(db.IntegrationConnections.Local);
    }

    [Fact]
    public async Task Persistence_rejects_active_workspace_scope_even_if_constructor_is_bypassed()
    {
        await using var db = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>()
                .UseNpgsql("Host=unused;Database=unused;Username=unused")
                .Options
        );
        var module = new SubscriptionModule(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "Reports",
            ModuleScope.Organization,
            null,
            DateTimeOffset.UtcNow
        );
        db.Attach(module);
        db.Entry(module).Property(x => x.Scope).CurrentValue = ModuleScope.Establishment;
        Assert.Throws<AdminDomainException>(() => db.SaveChanges());
        await Assert.ThrowsAsync<AdminDomainException>(() => db.SaveChangesAsync());
    }
}
