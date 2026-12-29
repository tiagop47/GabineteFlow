using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Domain.Exceptions;
using GabineteFlow.Admin.Tests.Fakes;
using GabineteFlow.Domain.Commercial;

namespace GabineteFlow.Admin.Tests.Services;

public sealed class CommercialCatalogTests
{
    [Fact]
    public async Task Unknown_modules_and_missing_dependencies_are_rejected_and_parent_cannot_be_revoked_first()
    {
        var repo = new InMemoryAdminRepository();
        var org = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var sub = new Subscription(
            Guid.NewGuid(),
            org,
            SubscriptionStatus.Active,
            now.AddDays(-1),
            now.AddDays(30),
            5
        );
        repo.Subscriptions.Add(sub);
        repo.SubscriptionModules.Add(
            new SubscriptionModule(Guid.NewGuid(), sub.Id, "Core", ModuleScope.Organization, null, now)
        );
        var service = new SubscriptionAdminService(repo, repo, repo, TimeProvider.System);
        await Assert.ThrowsAsync<AdminDomainException>(() =>
            service.AssignModuleAsync("actor", org, new AssignModuleRequest("Invented"), default)
        );
        await Assert.ThrowsAsync<AdminDomainException>(() =>
            service.AssignModuleAsync("actor", org, new AssignModuleRequest("Sms"), default)
        );
        Assert.Single(repo.SubscriptionModules);
        await service.AssignModuleAsync("actor", org, new AssignModuleRequest("communications"), default);
        Assert.True(
            ModuleCatalog.IsLicensed(
                repo.SubscriptionModules.Where(m => m.Active).Select(m => m.ModuleCode),
                "Communications"
            )
        );
        await Assert.ThrowsAsync<AdminDomainException>(() =>
            service.RevokeModuleAsync("actor", org, "Core", null, default)
        );
        await service.RevokeModuleAsync("actor", org, "Communications", null, default);
        Assert.All(repo.SubscriptionModules.Where(m => m.ModuleCode != "Core"), m => Assert.False(m.Active));
        Assert.Equal(2, repo.SubscriptionModules.Count); // License history is retained.
    }

    [Fact]
    public void Unknown_or_incomplete_entitlements_never_enable_a_channel()
    {
        Assert.False(ModuleCatalog.IsLicensed(["Sms"], "Sms"));
        Assert.False(ModuleCatalog.IsLicensed(["Communications"], "Sms"));
        Assert.False(ModuleCatalog.IsLicensed(["Invented"], "Invented"));
        Assert.False(ModuleCatalog.IsLicensed(["Communications", "Sms"], "Sms"));
        Assert.False(ModuleCatalog.IsLicensed(["Core", "Communications", "Sms"], "Sms"));
        Assert.True(ModuleCatalog.IsLicensed(["Core", "Communications"], "Communications"));
        Assert.DoesNotContain(ModuleCatalog.All, m => m.Code is "Sms" or "Email");
    }
}
