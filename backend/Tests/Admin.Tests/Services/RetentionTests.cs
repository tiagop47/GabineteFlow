using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Domain.Exceptions;
using GabineteFlow.Admin.Tests.Fakes;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Admin.Tests.Services;

public sealed class RetentionTests
{
    [Fact]
    public async Task Archive_preserves_connection_assignments_and_audits_actor_without_credentials()
    {
        var repository = new InMemoryAdminRepository();
        var connection = new IntegrationConnection(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "Connection",
            IntegrationProvider.Xd,
            "private-configuration",
            DateTimeOffset.UtcNow
        );
        var establishment = Guid.NewGuid();
        repository.IntegrationConnections.Add(connection);
        repository.EstablishmentIntegrations.Add(new EstablishmentIntegration(establishment, connection.Id));
        var service = new AdminApplicationService(repository, TimeProvider.System);
        await service.DeleteIntegrationAsync("operator", connection.Id, default);
        await service.DeleteIntegrationAsync("operator", connection.Id, default);

        Assert.Equal("Archived", Assert.Single(repository.IntegrationConnections).Status);
        Assert.Single(repository.EstablishmentIntegrations);
        Assert.Null(await repository.GetIntegrationByEstablishmentAsync(establishment, default));
        Assert.Single(repository.CommercialAuditEntries, x => x.Action == "Integration.Archived");
        Assert.Contains(
            repository.CommercialAuditEntries,
            x => x.Action == "Integration.AssignmentArchived" && x.Details!.Contains(establishment.ToString())
        );
        Assert.All(
            repository.CommercialAuditEntries,
            x =>
            {
                Assert.Equal("operator", x.ActorId);
                Assert.DoesNotContain("private-configuration", x.Details ?? "");
            }
        );
    }

    [Fact]
    public async Task Physical_deletion_and_audit_rewriting_are_blocked_for_sync_and_async_saves()
    {
        await using var db = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>()
                .UseNpgsql("Host=unused;Database=unused;Username=unused")
                .Options
        );
        var organization = new Organization(Guid.NewGuid(), "Company", null, null, DateTimeOffset.UtcNow);
        db.Attach(organization);
        db.Remove(organization);
        Assert.Throws<AdminDomainException>(() => db.SaveChanges());
        Assert.Throws<AdminDomainException>(() => db.SaveChanges(false));
        await Assert.ThrowsAsync<AdminDomainException>(() => db.SaveChangesAsync());
        await Assert.ThrowsAsync<AdminDomainException>(() => db.SaveChangesAsync(false));
        db.ChangeTracker.Clear();
        var audit = new CommercialAuditEntry(
            Guid.NewGuid(),
            "operator",
            "Created",
            "Organization",
            organization.Id,
            null,
            DateTimeOffset.UtcNow
        );
        db.Attach(audit);
        db.Entry(audit).Property(x => x.ActorId).CurrentValue = "someone-else";
        Assert.Throws<AdminDomainException>(() => db.SaveChanges());
        await Assert.ThrowsAsync<AdminDomainException>(() => db.SaveChangesAsync());
        db.Entry(audit).State = EntityState.Deleted;
        await Assert.ThrowsAsync<AdminDomainException>(() => db.SaveChangesAsync());
    }
}
