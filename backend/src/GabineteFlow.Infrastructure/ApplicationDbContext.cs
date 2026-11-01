using System.Reflection;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure.Access;
using GabineteFlow.Infrastructure.Configuration;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure;

public sealed class ApplicationDbContext(
    DbContextOptions<ApplicationDbContext> options,
    OrganizationDataScope? tenantScope = null
) : IdentityDbContext<AppUser>(options)
{
    public const string OrganizationFilter = "Tenant";

    /// <summary>Organization whose rows this context may see; null = system (no tenant filter),
    /// Guid.Empty = no tenant. A context created without a scope (CLI, design time) is system.</summary>
    public Guid? ScopedOrganizationId => tenantScope is null ? null : tenantScope.OrganizationId;

    internal string? AppliedOrganizationSession { get; set; }

    public DbSet<CatalogType> CatalogTypes => Set<CatalogType>();
    public DbSet<StaffMember> StaffMembers => Set<StaffMember>();
    public DbSet<ClinicOrganization> ClinicOrganizations => Set<ClinicOrganization>();
    public DbSet<PractitionerStaffLink> PractitionerStaffLinks => Set<PractitionerStaffLink>();
    public DbSet<GabineteFlow.Scheduling.Availability.PractitionerAvailability> PractitionerAvailability =>
        Set<GabineteFlow.Scheduling.Availability.PractitionerAvailability>();
    public DbSet<Clinic> Clinics => Set<Clinic>();
    public DbSet<Patient> Patients => Set<Patient>();
    public DbSet<Service> Services => Set<Service>();
    public DbSet<Practitioner> Practitioners => Set<Practitioner>();
    public DbSet<Appointment> Appointments => Set<Appointment>();
    public DbSet<ExternalCustomerReference> CustomerReferences => Set<ExternalCustomerReference>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();
    public DbSet<CashMovement> CashMovements => Set<CashMovement>();
    public DbSet<CashClosure> CashClosures => Set<CashClosure>();
    public DbSet<CashOpening> CashOpenings => Set<CashOpening>();
    public DbSet<ArticleFamily> ArticleFamilies => Set<ArticleFamily>();
    public DbSet<Article> Articles => Set<Article>();
    public DbSet<Sale> Sales => Set<Sale>();
    public DbSet<SaleLine> SaleLines => Set<SaleLine>();
    public DbSet<ClinicalRecord> ClinicalRecords => Set<ClinicalRecord>();
    public DbSet<PublicBookingSubmission> PublicBookingSubmissions => Set<PublicBookingSubmission>();
    public DbSet<OnlineBookingSettings> OnlineBookingSettings => Set<OnlineBookingSettings>();
    public DbSet<GabineteFlow.Scheduling.SmartScheduling.WaitlistEntry> WaitlistEntries =>
        Set<GabineteFlow.Scheduling.SmartScheduling.WaitlistEntry>();

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
        SaveChangesAsync(true, cancellationToken);

    public override async Task<int> SaveChangesAsync(
        bool acceptAllChangesOnSuccess,
        CancellationToken ct = default
    )
    {
        ProtectHistory();
        var dependents = ChangeTracker
            .Entries<ClinicEntity>()
            .Where(e => e.State == EntityState.Added && e.Metadata.FindProperty("OrganizationId") is not null)
            .ToArray();
        foreach (var entry in dependents)
        {
            var clinic = entry.Entity.ClinicId;
            var organization =
                ClinicOrganizations.Local.FirstOrDefault(x => x.ClinicId == clinic)?.OrganizationId
                ?? await ClinicOrganizations
                    .Where(x => x.ClinicId == clinic)
                    .Select(x => (Guid?)x.OrganizationId)
                    .SingleOrDefaultAsync(ct)
                ?? throw new GabineteFlow.Domain.Exceptions.DomainException(
                    "O gabinete não tem organização operacional definida."
                );
            var property = entry.Property<Guid>("OrganizationId");
            if (property.CurrentValue != Guid.Empty && property.CurrentValue != organization)
                throw new GabineteFlow.Domain.Exceptions.DomainException(
                    "O paciente e o gabinete não pertencem à mesma organização."
                );
            property.CurrentValue = organization;
        }
        return await base.SaveChangesAsync(acceptAllChangesOnSuccess, ct);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ProtectHistory();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    private void ProtectHistory()
    {
        foreach (var entry in ChangeTracker.Entries())
        {
            if (entry.Entity is AuditEntry && entry.State is EntityState.Modified or EntityState.Deleted)
                throw new GabineteFlow.Domain.Exceptions.DomainException(
                    "A auditoria é imutável: não pode ser alterada nem eliminada."
                );
            if (
                entry.State == EntityState.Deleted
                && entry.Entity
                    is ClinicEntity
                        or Clinic
                        or Patient
                        or StaffMember
                        or ClinicOrganization
                        or PractitionerStaffLink
                        or AppUser
                        or GabineteFlow.Scheduling.Availability.PractitionerAvailability
            )
                throw new GabineteFlow.Domain.Exceptions.DomainException(
                    "A eliminação física de registos não é permitida. Desative ou arquive para conservar a rastreabilidade."
                );
        }
    }

    protected override void OnConfiguring(DbContextOptionsBuilder options) =>
        options.AddInterceptors(OrganizationSessionInterceptor.Instance);

    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);
        model.HasPostgresExtension("btree_gist");
        // Substring search of patients ("%ana%") by name, phone and NIF.
        model.HasPostgresExtension("pg_trgm");

        model.ApplyConfiguration(new AppUserConfiguration());
        model.ApplyConfiguration(new ClinicConfiguration());
        model.ApplyConfiguration(new ClinicOrganizationConfiguration());
        model.ApplyConfiguration(new StaffMemberConfiguration());
        model.ApplyConfiguration(new PractitionerStaffLinkConfiguration());
        model.ApplyConfiguration(new PractitionerConfiguration());
        model.ApplyConfiguration(new ServiceConfiguration());
        model.ApplyConfiguration(new PractitionerAvailabilityConfiguration());
        model.ApplyConfiguration(new PatientConfiguration());
        model.ApplyConfiguration(new AppointmentConfiguration());
        model.ApplyConfiguration(new CatalogTypeConfiguration());
        model.ApplyConfiguration(new ClinicalRecordConfiguration());
        model.ApplyConfiguration(new CashMovementConfiguration());
        model.ApplyConfiguration(new CashClosureConfiguration());
        model.ApplyConfiguration(new CashOpeningConfiguration());
        model.ApplyConfiguration(new ArticleFamilyConfiguration());
        model.ApplyConfiguration(new ArticleConfiguration());
        model.ApplyConfiguration(new SaleConfiguration());
        model.ApplyConfiguration(new SaleLineConfiguration());
        model.ApplyConfiguration(new ExternalCustomerReferenceConfiguration());
        model.ApplyConfiguration(new AuditEntryConfiguration());
        model.ApplyConfiguration(new IdempotencyRecordConfiguration());
        model.ApplyConfiguration(new OnlineBookingSettingsConfiguration());
        model.ApplyConfiguration(new PublicBookingSubmissionConfiguration());
        model.ApplyConfiguration(new WaitlistEntryConfiguration());

        ApplyOrganizationFilters(model);
        // Communications module: its tables live in schema "communications"; the tenant filters stay the host's.
        model.ApplyCommunications(
            type => Filter(nameof(OrganizationOwned), type, model),
            type => Filter(nameof(ClinicOwned), type, model)
        );
    }

    // Every tenant-owned entity must be listed here; ModelTests fails when one is missing.
    // The same scope is enforced by PostgreSQL row-level security (migration TenantRowLevelSecurity).
    private void ApplyOrganizationFilters(ModelBuilder model)
    {
        model
            .Entity<ClinicOrganization>()
            .HasQueryFilter(
                OrganizationFilter,
                x => ScopedOrganizationId == null || x.OrganizationId == ScopedOrganizationId
            );
        model
            .Entity<Clinic>()
            .HasQueryFilter(
                OrganizationFilter,
                x => ScopedOrganizationId == null || ClinicOrganizations.Any(o => o.ClinicId == x.Id)
            );

        OrganizationOwned<Patient>(model);
        OrganizationOwned<StaffMember>(model);
        OrganizationOwned<PractitionerStaffLink>(model);
        OrganizationOwned<Appointment>(model);
        OrganizationOwned<GabineteFlow.Scheduling.SmartScheduling.WaitlistEntry>(model);
        OrganizationOwned<CashMovement>(model);
        OrganizationOwned<CashClosure>(model);
        OrganizationOwned<CashOpening>(model);
        OrganizationOwned<ArticleFamily>(model);
        OrganizationOwned<Article>(model);
        OrganizationOwned<Sale>(model);
        OrganizationOwned<SaleLine>(model);
        OrganizationOwned<ClinicalRecord>(model);
        OrganizationOwned<ExternalCustomerReference>(model);

        ClinicOwned<Service>(model);
        ClinicOwned<Practitioner>(model);
        ClinicOwned<CatalogType>(model);
        ClinicOwned<AuditEntry>(model);
        ClinicOwned<IdempotencyRecord>(model);
        ClinicOwned<OnlineBookingSettings>(model);
        ClinicOwned<PublicBookingSubmission>(model);
        ClinicOwned<GabineteFlow.Scheduling.Availability.PractitionerAvailability>(model);
    }

    private void Filter(string method, Type entity, ModelBuilder model) =>
        GetType()
            .GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!
            .MakeGenericMethod(entity)
            .Invoke(this, [model]);

    private void OrganizationOwned<T>(ModelBuilder model)
        where T : class =>
        model
            .Entity<T>()
            .HasQueryFilter(
                OrganizationFilter,
                x =>
                    ScopedOrganizationId == null
                    || EF.Property<Guid>(x, "OrganizationId") == ScopedOrganizationId
            );

    // ClinicOrganizations is itself filtered, so this only matches clinics of the current organization.
    private void ClinicOwned<T>(ModelBuilder model)
        where T : class =>
        model
            .Entity<T>()
            .HasQueryFilter(
                OrganizationFilter,
                x =>
                    ScopedOrganizationId == null
                    || ClinicOrganizations.Any(o => o.ClinicId == EF.Property<Guid>(x, "ClinicId"))
            );
}
