using GabineteFlow.Admin.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Admin.Core.Persistence;

public sealed class OperationalClinic(Guid id, string name, string timeZone)
{
    public Guid Id { get; set; } = id;
    public string Name { get; set; } = name;
    public string TimeZone { get; set; } = timeZone;
}

public sealed class AdminDbContext(DbContextOptions<AdminDbContext> options) : DbContext(options)
{
    public DbSet<Organization> Organizations => Set<Organization>();
    public DbSet<Establishment> Establishments => Set<Establishment>();
    public DbSet<Subscription> Subscriptions => Set<Subscription>();
    public DbSet<SubscriptionModule> SubscriptionModules => Set<SubscriptionModule>();
    public DbSet<EstablishmentAccess> EstablishmentAccesses => Set<EstablishmentAccess>();
    public DbSet<CommercialAuditEntry> CommercialAuditEntries => Set<CommercialAuditEntry>();
    public DbSet<IntegrationConnection> IntegrationConnections => Set<IntegrationConnection>();
    public DbSet<EstablishmentIntegration> EstablishmentIntegrations => Set<EstablishmentIntegration>();
    public DbSet<OperationalClinic> OperationalClinics => Set<OperationalClinic>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);
        model.ApplyConfigurationsFromAssembly(typeof(AdminDbContext).Assembly);
    }
}
