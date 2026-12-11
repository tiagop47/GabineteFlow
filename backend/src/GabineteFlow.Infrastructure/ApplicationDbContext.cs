using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure.Configuration;
using GabineteFlow.Invoicing;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure;

public sealed class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
    : IdentityDbContext<AppUser>(options)
{
    public DbSet<CatalogType> CatalogTypes => Set<CatalogType>();
    public DbSet<Equipment> Equipment => Set<Equipment>();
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
    public DbSet<AppointmentPreIntake> AppointmentPreIntakes => Set<AppointmentPreIntake>();
    public DbSet<ExternalCustomerReference> CustomerReferences => Set<ExternalCustomerReference>();
    public DbSet<ErasedXdCustomer> ErasedXdCustomers => Set<ErasedXdCustomer>();
    public DbSet<XdContactState> XdContactStates => Set<XdContactState>();
    public DbSet<XdSyncLease> XdSyncLeases => Set<XdSyncLease>();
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
    internal DbSet<ClinicalRecordSubmission> ClinicalRecordSubmissions => Set<ClinicalRecordSubmission>();
    public DbSet<PublicBookingSubmission> PublicBookingSubmissions => Set<PublicBookingSubmission>();
    public DbSet<OnlineBookingSettings> OnlineBookingSettings => Set<OnlineBookingSettings>();
    public DbSet<PublicProfile> PublicProfiles => Set<PublicProfile>();
    public DbSet<PublicNews> PublicNews => Set<PublicNews>();
    public DbSet<OnlineBookingCoverPhoto> OnlineBookingCoverPhotos => Set<OnlineBookingCoverPhoto>();
    internal DbSet<PatientPortalLink> PatientPortalLinks => Set<PatientPortalLink>();
    public DbSet<GabineteFlow.Scheduling.SmartScheduling.WaitlistEntry> WaitlistEntries =>
        Set<GabineteFlow.Scheduling.SmartScheduling.WaitlistEntry>();
    public DbSet<SessionPackTemplate> SessionPackTemplates => Set<SessionPackTemplate>();
    public DbSet<PatientSessionPack> PatientSessionPacks => Set<PatientSessionPack>();
    public DbSet<SessionPackLedgerEntry> SessionPackLedgerEntries => Set<SessionPackLedgerEntry>();
    public DbSet<DocumentTemplateVersion> DocumentTemplateVersions => Set<DocumentTemplateVersion>();
    public DbSet<SigningRequest> SigningRequests => Set<SigningRequest>();
    public DbSet<SignedDocument> SignedDocuments => Set<SignedDocument>();
    public DbSet<DocumentRevocation> DocumentRevocations => Set<DocumentRevocation>();
    public DbSet<StaffPinCredential> StaffPinCredentials => Set<StaffPinCredential>();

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
                    "O cliente e o gabinete não pertencem à mesma organização."
                );
            property.CurrentValue = organization;
        }
        return await this.SaveWithMessagePrivacyAsync(
            () => base.SaveChangesAsync(acceptAllChangesOnSuccess, ct),
            ct
        );
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ProtectHistory();
        if (this.HasPendingCommunicationWrites())
            throw new InvalidOperationException("Use SaveChangesAsync para alterações com notificações.");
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
                entry.Entity is SessionPackLedgerEntry
                && entry.State is EntityState.Modified or EntityState.Deleted
            )
                throw new GabineteFlow.Domain.Exceptions.DomainException(
                    "O extrato de sessões é imutável: não pode ser alterado nem eliminado."
                );
            // Signed proofs and revocation events are evidence: never changed after insertion.
            if (
                entry.Entity is SignedDocument or DocumentRevocation
                && entry.State is EntityState.Modified or EntityState.Deleted
            )
                throw new GabineteFlow.Domain.Exceptions.DomainException(
                    "A prova assinada é imutável: não pode ser alterada nem eliminada."
                );
            if (
                entry.Entity is IFiscalHistory && entry.State == EntityState.Deleted
                || entry.Entity is FiscalDocumentEvent && entry.State == EntityState.Modified
            )
                throw new GabineteFlow.Domain.Exceptions.DomainException(
                    "O histórico fiscal não pode ser eliminado e os seus eventos são imutáveis."
                );
            if (entry.Entity is DocumentTemplateVersion && entry.State == EntityState.Deleted)
                throw new GabineteFlow.Domain.Exceptions.DomainException(
                    "As versões publicadas de documentos não podem ser eliminadas."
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

    /// <summary>Translated to gf_unaccent: names are found with or without accents.</summary>
    public static string Unaccent(string value) => throw new NotSupportedException();

    internal static string RegexpReplace(string value, string pattern, string replacement, string flags) =>
        throw new NotSupportedException();

    protected override void OnConfiguring(DbContextOptionsBuilder options) => options.AddRowLocking();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model
            .HasDbFunction(typeof(ApplicationDbContext).GetMethod(nameof(Unaccent))!)
            .HasName("gf_unaccent")
            .HasSchema("public");
        // The global flag is needed where a stored phone has several groups of separators.
        model
            .HasDbFunction(() => RegexpReplace(null!, null!, null!, null!))
            .HasName("regexp_replace")
            .IsBuiltIn();
        base.OnModelCreating(model);
        model.HasPostgresExtension("btree_gist");
        // Substring search of patients ("%ana%") by name, phone and NIF.
        model.HasPostgresExtension("pg_trgm");

        model.ApplyConfiguration(new AppUserConfiguration());
        model.ApplyConfiguration(new PatientPortalLinkConfiguration());
        model.ApplyConfiguration(new ClinicConfiguration());
        model.ApplyConfiguration(new ClinicOrganizationConfiguration());
        model.ApplyConfiguration(new StaffMemberConfiguration());
        model.ApplyConfiguration(new PractitionerStaffLinkConfiguration());
        model.ApplyConfiguration(new PractitionerConfiguration());
        model.ApplyConfiguration(new ServiceConfiguration());
        model.ApplyConfiguration(new PractitionerAvailabilityConfiguration());
        model.ApplyConfiguration(new PatientConfiguration());
        model.ApplyConfiguration(new AppointmentConfiguration());
        model.ApplyConfiguration(new AppointmentPreIntakeConfiguration());
        model.ApplyConfiguration(new CatalogTypeConfiguration());
        model.ApplyConfiguration(new EquipmentConfiguration());
        model.ApplyConfiguration(new ClinicalRecordConfiguration());
        model.Entity<ClinicalRecordSubmission>(builder =>
        {
            builder.HasKey(x => new
            {
                x.ClinicId,
                x.ActorId,
                x.KeyHash,
            });
            builder.Property(x => x.ActorId).HasMaxLength(450);
            builder.Property(x => x.KeyHash).HasMaxLength(64);
            builder.Property(x => x.RequestHash).HasMaxLength(64);
            builder.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            builder.HasIndex(x => x.CreatedAt);
            builder
                .HasOne<ClinicalRecord>()
                .WithMany()
                .HasForeignKey(x => new { x.ClinicId, x.ClinicalRecordId })
                .HasPrincipalKey(x => new { x.ClinicId, x.Id })
                .OnDelete(DeleteBehavior.Restrict);
        });
        model.ApplyConfiguration(new CashMovementConfiguration());
        model.ApplyConfiguration(new CashClosureConfiguration());
        model.ApplyConfiguration(new CashOpeningConfiguration());
        model.ApplyConfiguration(new ArticleFamilyConfiguration());
        model.ApplyConfiguration(new ArticleConfiguration());
        model.ApplyConfiguration(new SaleConfiguration());
        model.ApplyConfiguration(new SaleLineConfiguration());
        model.ApplyConfiguration(new ExternalCustomerReferenceConfiguration());
        model.ApplyConfiguration(new ErasedXdCustomerConfiguration());
        model.ApplyConfiguration(new XdContactStateConfiguration());
        model.ApplyConfiguration(new XdSyncLeaseConfiguration());
        model.ApplyConfiguration(new AuditEntryConfiguration());
        model.ApplyConfiguration(new IdempotencyRecordConfiguration());
        model.ApplyConfiguration(new OnlineBookingSettingsConfiguration());
        model.ApplyConfiguration(new PublicProfileConfiguration());
        model.ApplyConfiguration(new PublicNewsConfiguration());
        model.ApplyConfiguration(new OnlineBookingPhotoConfiguration());
        model.ApplyConfiguration(new OnlineBookingCoverPhotoConfiguration());
        model.ApplyConfiguration(new PublicBookingSubmissionConfiguration());
        model.ApplyConfiguration(new WaitlistEntryConfiguration());
        model.ApplyConfiguration(new SessionPackTemplateConfiguration());
        model.ApplyConfiguration(new PatientSessionPackConfiguration());
        model.ApplyConfiguration(new SessionPackLedgerEntryConfiguration());
        model.ApplyConfiguration(new DocumentTemplateVersionConfiguration());
        model.ApplyConfiguration(new SigningRequestConfiguration());
        model.ApplyConfiguration(new SignedDocumentConfiguration());
        model.ApplyConfiguration(new DocumentRevocationConfiguration());
        model.ApplyConfiguration(new StaffPinCredentialConfiguration());

        model.ApplyCommunications();
        model.ApplyInvoicing();
    }
}
