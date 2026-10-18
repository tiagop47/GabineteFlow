using GabineteFlow.Domain.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure;

public sealed class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
    : IdentityDbContext<AppUser>(options)
{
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
    public DbSet<ClinicalRecord> ClinicalRecords => Set<ClinicalRecord>();

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
        SaveChangesAsync(true, cancellationToken);

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken ct = default)
    {
        ProtectHistory();
        var dependents = ChangeTracker.Entries<ClinicEntity>().Where(e => e.State == EntityState.Added
            && e.Metadata.FindProperty("OrganizationId") is not null).ToArray();
        foreach (var entry in dependents)
        {
            var clinic = entry.Entity.ClinicId;
            var organization = ClinicOrganizations.Local.FirstOrDefault(x => x.ClinicId == clinic)?.OrganizationId
                ?? await ClinicOrganizations.Where(x => x.ClinicId == clinic).Select(x => (Guid?)x.OrganizationId).SingleOrDefaultAsync(ct)
                ?? throw new GabineteFlow.Domain.Exceptions.DomainException("O gabinete não tem organização operacional definida.");
            var property = entry.Property<Guid>("OrganizationId");
            if (property.CurrentValue != Guid.Empty && property.CurrentValue != organization)
                throw new GabineteFlow.Domain.Exceptions.DomainException("O paciente e o gabinete não pertencem à mesma organização.");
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
                throw new GabineteFlow.Domain.Exceptions.DomainException("A auditoria é imutável: não pode ser alterada nem eliminada.");
            if (entry.State == EntityState.Deleted && entry.Entity is ClinicEntity or Clinic or Patient or StaffMember
                or ClinicOrganization or PractitionerStaffLink or AppUser or GabineteFlow.Scheduling.Availability.PractitionerAvailability)
                throw new GabineteFlow.Domain.Exceptions.DomainException("A eliminação física de registos não é permitida. Desative ou arquive para conservar a rastreabilidade.");
        }
    }

    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);
        model.HasPostgresExtension("btree_gist");
        model.ApplyConfigurationsFromAssembly(typeof(ApplicationDbContext).Assembly);
    }
}
