using GabineteFlow.Admin.Core.Configuration;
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
    public DbSet<PlatformAdministrator> PlatformAdministrators => Set<PlatformAdministrator>();
    public DbSet<Organization> Organizations => Set<Organization>();

    public DbSet<GabineteFlow.Admin.Core.Safety.CommunicationReservation> CommunicationReservations =>
        Set<GabineteFlow.Admin.Core.Safety.CommunicationReservation>();

    public DbSet<OrganizationLeader> OrganizationLeaders => Set<OrganizationLeader>();
    public DbSet<Establishment> Establishments => Set<Establishment>();
    public DbSet<Subscription> Subscriptions => Set<Subscription>();
    public DbSet<SubscriptionModule> SubscriptionModules => Set<SubscriptionModule>();
    public DbSet<EstablishmentAccess> EstablishmentAccesses => Set<EstablishmentAccess>();
    public DbSet<CommercialAuditEntry> CommercialAuditEntries => Set<CommercialAuditEntry>();
    public DbSet<IntegrationConnection> IntegrationConnections => Set<IntegrationConnection>();
    public DbSet<EstablishmentIntegration> EstablishmentIntegrations => Set<EstablishmentIntegration>();
    public DbSet<OperationalClinic> OperationalClinics => Set<OperationalClinic>();
    public DbSet<BackupPolicy> BackupPolicies => Set<BackupPolicy>();
    public DbSet<BackupDestination> BackupDestinations => Set<BackupDestination>();
    public DbSet<BackupRun> BackupRuns => Set<BackupRun>();
    public DbSet<PlatformError> PlatformErrors => Set<PlatformError>();
    public DbSet<GabineteFlow.Admin.Core.Credits.SmsWallet> SmsWallets => Set<GabineteFlow.Admin.Core.Credits.SmsWallet>();
    public DbSet<GabineteFlow.Admin.Core.Credits.SmsLedgerEntry> SmsLedger => Set<GabineteFlow.Admin.Core.Credits.SmsLedgerEntry>();

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ProtectHistory();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
        SaveChangesAsync(true, cancellationToken);

    public override Task<int> SaveChangesAsync(
        bool acceptAllChangesOnSuccess,
        CancellationToken cancellationToken = default
    )
    {
        ProtectHistory();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void ProtectHistory()
    {
        foreach (var entry in ChangeTracker.Entries())
        {
            if (
                entry.Entity is SubscriptionModule module
                && module.Active
                && (entry.State is EntityState.Added or EntityState.Modified)
                && (
                    module.Scope != GabineteFlow.Admin.Domain.Enums.ModuleScope.Organization
                    || module.EstablishmentId is not null
                )
            )
                throw new GabineteFlow.Admin.Domain.Exceptions.AdminDomainException(
                    "Os módulos ativos só podem pertencer à organização inteira."
                );
            if (
                entry.Entity is CommercialAuditEntry or GabineteFlow.Admin.Core.Credits.SmsLedgerEntry
                && entry.State is EntityState.Modified or EntityState.Deleted
            )
                throw new GabineteFlow.Admin.Domain.Exceptions.AdminDomainException(
                    "A auditoria é imutável: não pode ser alterada nem eliminada."
                );
            // Current integration mappings are replaced explicitly; their previous values
            // are retained in commercial audit by the application service in the same transaction.
            if (
                entry.State == EntityState.Deleted
                && entry.Entity is not EstablishmentIntegration
                && entry.Entity is not PlatformError
            )
                throw new GabineteFlow.Admin.Domain.Exceptions.AdminDomainException(
                    "A eliminação física de registos não é permitida. Desative ou arquive para conservar a rastreabilidade."
                );
        }
    }

    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);
        model.HasPostgresExtension("btree_gist");

        model.ApplyConfiguration(new PlatformAdministratorConfiguration());
        model.ApplyConfiguration(new SmsWalletConfiguration());
        model.ApplyConfiguration(new SmsLedgerEntryConfiguration());
        model.ApplyConfiguration(new OrganizationConfiguration());
        model.ApplyConfiguration(new OrganizationLeaderConfiguration());
        model.ApplyConfiguration(new EstablishmentConfiguration());
        model.ApplyConfiguration(new SubscriptionConfiguration());
        model.ApplyConfiguration(new SubscriptionModuleConfiguration());
        model.ApplyConfiguration(new EstablishmentAccessConfiguration());
        model.ApplyConfiguration(new CommercialAuditEntryConfiguration());
        model.ApplyConfiguration(new IntegrationConnectionConfiguration());
        model.ApplyConfiguration(new EstablishmentIntegrationConfiguration());
        model.ApplyConfiguration(new OperationalClinicConfiguration());
        model.ApplyConfiguration(new CommunicationReservationConfiguration());
        model.ApplyConfiguration(new BackupPolicyConfiguration());
        model.ApplyConfiguration(new BackupDestinationConfiguration());
        model.ApplyConfiguration(new BackupRunConfiguration());
        model.ApplyConfiguration(new PlatformErrorConfiguration());
    }
}
