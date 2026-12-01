using System.Data;
using System.Text.Json;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed class OnlineBookingRepository(
    ApplicationDbContext db,
    ISlotRepository? slots = null,
    TimeProvider? clock = null
) : IOnlineBookingRepository
{
    private ISlotRepository Slots => slots ?? new SlotRepository(db, new AgendaAccessContext());

    private DateTimeOffset FreshNow(DateTimeOffset initial)
    {
        if (clock is null)
            return initial;
        var current = clock.GetUtcNow();
        return current > initial ? current : initial;
    }

    public async Task<OnlineBookingReceipt> ExecuteRequestAsync<TPrepared>(
        Guid clinic,
        string key,
        string hash,
        DateTimeOffset now,
        Func<Task<TPrepared>> prepare,
        Func<TPrepared, Task<OnlineBookingReceipt>> commit,
        CancellationToken ct
    )
    {
        // Fast path: replay an already-stored receipt without acquiring the clinic lock or searching slots.
        var existing = await ReplaySubmissionAsync(clinic, key, hash, ct);
        if (existing is not null)
            return existing;

        // Heavy read-only validation and slot search run outside the clinic-wide lock.
        var prepared = await prepare();
        db.ChangeTracker.Clear();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Serializes the per-clinic pending limit, per-phone limit and patient creation across API instances.
        await db.Database.AdvisoryLockAsync($"public-booking:{clinic}", ct);
        var replay = await ReplaySubmissionAsync(clinic, key, hash, ct);
        if (replay is not null)
            return replay;
        await RequireActiveEstablishmentAsync(clinic, ct);
        if (await db.Appointments.CountAsync(x => x.ClinicId == clinic && x.PendingApproval, ct) >= 200)
        {
            // Sweep only a bounded mini-batch when the cap is reached instead of scanning on every submission.
            await ExpireAsync(db, clinic, now, ct, limit: 200);
            if (await db.Appointments.CountAsync(x => x.ClinicId == clinic && x.PendingApproval, ct) >= 200)
                throw new ConflictException(
                    "O gabinete tem muitos pedidos em análise. Contacte-o diretamente."
                );
        }
        var receipt = await commit(prepared);
        db.PublicBookingSubmissions.Add(new(clinic, key, hash, JsonSerializer.Serialize(receipt), now));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return receipt;
    }

    // Suspension lives in the admin schema on the same database and the leader's update holds
    // FOR UPDATE on the establishment row until commit. FOR SHARE here waits for that commit and
    // then sees the new state; concurrent public writers share the lock and never block each other.
    // A missing row belongs to a standalone clinic, which cannot be suspended; read errors propagate.
    private async Task RequireActiveEstablishmentAsync(Guid clinic, CancellationToken ct)
    {
        await using var admin = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(db.Database.GetDbConnection()).Options
        );
        if (db.Database.CurrentTransaction is { } transaction)
            await admin.Database.UseTransactionAsync(transaction.GetDbTransaction(), ct);
        var active = await admin
            .Establishments.AsNoTracking()
            .Where(x => x.Id == clinic)
            .ForShare()
            .Select(x => (bool?)x.Active)
            .SingleOrDefaultAsync(ct);
        if (active == false)
            throw new NotFoundException();
    }

    private async Task<OnlineBookingReceipt?> ReplaySubmissionAsync(
        Guid clinic,
        string key,
        string hash,
        CancellationToken ct
    )
    {
        var replay = await db
            .PublicBookingSubmissions.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ClinicId == clinic && x.Key == key, ct);
        if (replay is null)
            return null;
        if (replay.RequestHash != hash)
            throw new ConflictException("Idempotency-Key já usada com dados diferentes.");
        return JsonSerializer.Deserialize<OnlineBookingReceipt>(replay.ReceiptJson)!;
    }

    internal static async Task<int> ExpireAsync(
        ApplicationDbContext db,
        Guid? clinic,
        DateTimeOffset now,
        CancellationToken ct,
        int limit = 5000
    )
    {
        // Row locks must cover both the cancellation and its audit; another instance skips these rows.
        await using var transaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct)
            : null;
        var expired = await db
            .Appointments.AsNoTracking()
            .Where(x =>
                (clinic == null || x.ClinicId == clinic)
                && x.PendingApproval
                && (
                    x.ProposalStatus == AppointmentProposalStatus.Proposed
                        ? x.ProposalExpiresAt <= now
                        : x.OnlineRequestExpiresAt <= now
                )
            )
            .Select(x => new
            {
                x.Id,
                x.ClinicId,
                HasProposal = x.ProposalStatus == AppointmentProposalStatus.Proposed,
            })
            .Take(limit)
            .ForUpdateSkipLocked()
            .ToListAsync(ct);
        if (expired.Count == 0)
            return 0;
        var ids = expired.Select(x => x.Id).ToList();
        var cancelled = await db
            .Appointments.Where(x => ids.Contains(x.Id))
            .ExecuteUpdateAsync(
                set =>
                    set.SetProperty(x => x.PendingApproval, false)
                        .SetProperty(x => x.Status, AppointmentStatus.Cancelled)
                        .SetProperty(
                            x => x.ProposalStatus,
                            x =>
                                x.ProposalStatus == AppointmentProposalStatus.Proposed
                                    ? AppointmentProposalStatus.Expired
                                    : x.ProposalStatus
                        )
                        .SetProperty(x => x.Version, x => x.Version + 1),
                ct
            );
        db.AuditEntries.AddRange(
            expired.Select(x => new AuditEntry(
                x.ClinicId,
                "online-booking-expiry",
                x.HasProposal ? "Appointment.ProposalExpired" : "Appointment.OnlineExpired",
                x.Id,
                now
            ))
        );
        await db.SaveChangesAsync(ct);
        if (transaction is not null)
            await transaction.CommitAsync(ct);
        return cancelled;
    }

    public async Task<PublicBookingTarget?> FindEnabledBySlugAsync(string slug, CancellationToken ct) =>
        await (
            from settings in db.OnlineBookingSettings.AsNoTracking()
            join owner in db.ClinicOrganizations.AsNoTracking() on settings.ClinicId equals owner.ClinicId
            where settings.Slug == slug && settings.Enabled
            select new PublicBookingTarget(settings.ClinicId, owner.OrganizationId)
        ).SingleOrDefaultAsync(ct);

    public async Task<PublicBookingTarget?> FindPublicPageBySlugAsync(string slug, CancellationToken ct) =>
        await (
            from settings in db.OnlineBookingSettings.AsNoTracking()
            join owner in db.ClinicOrganizations.AsNoTracking() on settings.ClinicId equals owner.ClinicId
            join profile in db.PublicProfiles.AsNoTracking()
                on settings.ClinicId equals profile.ClinicId
                into profiles
            from profile in profiles.DefaultIfEmpty()
            where
                settings.Slug == slug
                && (
                    profile != null && profile.PagePublished != null
                        ? profile.PagePublished.Value
                        : settings.Enabled
                )
            select new PublicBookingTarget(settings.ClinicId, owner.OrganizationId)
        ).SingleOrDefaultAsync(ct);

    public async Task<byte[]?> GetCoverImageAsync(Guid clinic, string slug, CancellationToken ct) =>
        await (
            from cover in db.OnlineBookingCoverPhotos.AsNoTracking()
            join settings in db.OnlineBookingSettings.AsNoTracking()
                on cover.ClinicId equals settings.ClinicId
            join profile in db.PublicProfiles.AsNoTracking()
                on settings.ClinicId equals profile.ClinicId
                into profiles
            from profile in profiles.DefaultIfEmpty()
            where
                cover.ClinicId == clinic
                && settings.Slug == slug
                && (
                    profile != null && profile.PagePublished != null
                        ? profile.PagePublished.Value
                        : settings.Enabled
                )
            select cover.Png
        ).SingleOrDefaultAsync(ct);

    public async Task<PublicBookingTarget?> FindPortalAccessBySlugAsync(string slug, CancellationToken ct) =>
        await (
            from settings in db.OnlineBookingSettings.AsNoTracking()
            join owner in db.ClinicOrganizations.AsNoTracking() on settings.ClinicId equals owner.ClinicId
            where settings.Slug == slug
            select new PublicBookingTarget(settings.ClinicId, owner.OrganizationId)
        ).SingleOrDefaultAsync(ct);

    public async Task<PublicBookingTarget?> FindPublicAccessBySlugAsync(string slug, CancellationToken ct) =>
        await (
            from settings in db.OnlineBookingSettings.AsNoTracking()
            join owner in db.ClinicOrganizations.AsNoTracking() on settings.ClinicId equals owner.ClinicId
            join clinic in db.Clinics.AsNoTracking() on settings.ClinicId equals clinic.Id into clinics
            from clinic in clinics.DefaultIfEmpty()
            join profile in db.PublicProfiles.AsNoTracking()
                on settings.ClinicId equals profile.ClinicId
                into profiles
            from profile in profiles.DefaultIfEmpty()
            where
                settings.Slug == slug
                && (settings.Enabled || (profile != null && profile.PagePublished == true))
            select new PublicBookingTarget(settings.ClinicId, owner.OrganizationId)
            {
                ClinicName = clinic == null ? null : clinic.Name,
            }
        ).SingleOrDefaultAsync(ct);

    public Task<OnlineBookingSettings?> GetSettingsAsync(Guid clinic, CancellationToken ct) =>
        db.OnlineBookingSettings.SingleOrDefaultAsync(x => x.ClinicId == clinic, ct);

    public async Task<PublicHomeContent?> GetEnabledHomeAsync(Guid clinic, string slug, CancellationToken ct)
    {
        await using var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        await db.Database.ReadOnlyTransactionAsync(ct);
        var home = await (
            from settings in db.OnlineBookingSettings.AsNoTracking()
            join establishment in db.Clinics.AsNoTracking() on settings.ClinicId equals establishment.Id
            join profile in db.PublicProfiles.AsNoTracking()
                on settings.ClinicId equals profile.ClinicId
                into profiles
            from profile in profiles.DefaultIfEmpty()
            where
                settings.ClinicId == clinic
                && settings.Slug == slug
                && (
                    profile != null && profile.PagePublished != null
                        ? profile.PagePublished.Value
                        : settings.Enabled
                )
            select new
            {
                establishment.Name,
                establishment.TimeZone,
                settings.Intro,
                settings.Enabled,
                settings.ServiceIds,
                Profile = profile,
            }
        ).SingleOrDefaultAsync(ct);
        if (home is null)
            return null;
        var services = await ListHomeServicesAsync(
            clinic,
            home.ServiceIds,
            home.Profile?.ShowPrices == true,
            ct
        );
        var team = await ListBookablePractitionersAsync(clinic, ct);
        var equipment = home.Profile?.ShowEquipment == true ? await ListHomeEquipmentAsync(clinic, ct) : [];
        var news = await ListPublishedNewsAsync(clinic, ct);
        var hasCover = await db
            .OnlineBookingCoverPhotos.AsNoTracking()
            .AnyAsync(x => x.ClinicId == clinic && x.Png != null, ct);
        await snapshot.CommitAsync(ct);
        return new(
            home.Name,
            home.TimeZone,
            home.Intro,
            home.Profile,
            services,
            team,
            equipment.Select(item => item.Equipment).ToList(),
            home.Enabled,
            news,
            hasCover,
            equipment.Where(item => item.HasPhoto).Select(item => item.Equipment.Id).ToHashSet()
        );
    }

    public async Task<IReadOnlyList<PublicStoreRow>> ListPublishedStoresAsync(
        Guid organizationId,
        IReadOnlyCollection<Guid> clinicIds,
        CancellationToken ct
    ) =>
        await (
            from settings in db.OnlineBookingSettings.AsNoTracking()
            join owner in db.ClinicOrganizations.AsNoTracking() on settings.ClinicId equals owner.ClinicId
            join clinic in db.Clinics.AsNoTracking() on settings.ClinicId equals clinic.Id
            join profile in db.PublicProfiles.AsNoTracking()
                on settings.ClinicId equals profile.ClinicId
                into profiles
            from profile in profiles.DefaultIfEmpty()
            join cover in db.OnlineBookingCoverPhotos.AsNoTracking()
                on settings.ClinicId equals cover.ClinicId
                into covers
            from cover in covers.DefaultIfEmpty()
            where
                owner.OrganizationId == organizationId
                && clinicIds.Contains(settings.ClinicId)
                && (
                    profile != null && profile.PagePublished != null
                        ? profile.PagePublished.Value
                        : settings.Enabled
                )
            orderby clinic.Name
            select new PublicStoreRow(
                settings.ClinicId,
                settings.Slug,
                clinic.Name,
                profile != null && profile.ShowContacts ? profile.AddressLine : null,
                profile != null && profile.ShowContacts ? profile.PostalCode : null,
                profile != null && profile.ShowContacts ? profile.City : null,
                profile != null && profile.ShowContacts ? profile.Phone : null,
                cover != null && cover.Png != null,
                settings.Enabled
            )
        ).ToListAsync(ct);

    private async Task<IReadOnlyList<PublicNewsItem>> ListPublishedNewsAsync(
        Guid clinic,
        CancellationToken ct
    ) =>
        await db
            .PublicNews.AsNoTracking()
            .Where(x =>
                x.ClinicId == clinic && x.Status == PublicNewsStatus.Published && x.PublishedAt != null
            )
            .OrderByDescending(x => x.PublishedAt)
            .ThenByDescending(x => x.Id)
            .Select(x => new PublicNewsItem(x.Id, x.Title, x.Body, x.PublishedAt!.Value))
            .ToListAsync(ct);

    public async Task SaveSettingsAsync(
        OnlineBookingSettings settings,
        bool isNew,
        ClinicContext context,
        CancellationToken ct
    )
    {
        if (settings.ClinicId != context.ClinicId)
            throw new NotFoundException();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.AdvisoryLockAsync($"online-booking-settings:{context.ClinicId}", ct);
        var existingServiceIds = await db
            .OnlineBookingSettings.AsNoTracking()
            .Where(x => x.ClinicId == context.ClinicId)
            .Select(x => x.ServiceIds)
            .SingleOrDefaultAsync(ct);
        if (isNew && existingServiceIds is not null)
            throw new StaleVersionException();
        var added = settings.ServiceIds.Except(existingServiceIds ?? []).ToArray();
        if (added.Length > 0 && (await ListServicesAsync(context.ClinicId, added, ct)).Count != added.Length)
            throw new DomainException(
                "Um dos serviços escolhidos não existe ou está inativo neste gabinete."
            );
        if (settings.Enabled && (await ListBookablePractitionersAsync(context.ClinicId, ct)).Count == 0)
            throw new DomainException(
                "Configure a disponibilidade de pelo menos um profissional antes de ativar a marcação online."
            );
        if (isNew)
            db.OnlineBookingSettings.Add(settings);
        db.AuditEntries.Add(
            new(
                context.ClinicId,
                context.ActorId,
                "OnlineBooking.SettingsUpdated",
                context.ClinicId,
                DateTimeOffset.UtcNow
            )
        );
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new StaleVersionException();
        }
        catch (DbUpdateException ex)
            when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pg)
        {
            // Two concurrent initial saves on the same clinic violate PK_OnlineBookingSettings (412),
            // whereas a slug already owned by another clinic violates IX_OnlineBookingSettings_Slug (409).
            if (string.Equals(pg.ConstraintName, "PK_OnlineBookingSettings", StringComparison.Ordinal))
                throw new StaleVersionException();
            throw new ConflictException(
                "Esse endereço já está a ser usado por outro gabinete. Escolha outro."
            );
        }
    }

    public async Task<(string Name, string TimeZone)> GetClinicAsync(Guid clinic, CancellationToken ct)
    {
        var row =
            await db
                .Clinics.AsNoTracking()
                .Where(x => x.Id == clinic)
                .Select(x => new { x.Name, x.TimeZone })
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        return (row.Name, row.TimeZone);
    }

    public async Task<IReadOnlyList<PublicService>> ListServicesAsync(
        Guid clinic,
        IReadOnlyList<Guid> ids,
        CancellationToken ct
    ) =>
        await PublishedServices(clinic, ids)
            .Select(x => new PublicService(x.Id, x.Name, x.DurationMinutes, x.EquipmentId))
            .ToListAsync(ct);

    private async Task<IReadOnlyList<PublicHomeService>> ListHomeServicesAsync(
        Guid clinic,
        IReadOnlyList<Guid> ids,
        bool includePrices,
        CancellationToken ct
    ) =>
        await PublishedServices(clinic, ids)
            .Select(x => new PublicHomeService(
                x.Id,
                x.Name,
                x.DurationMinutes,
                x.Description,
                db.CatalogTypes.Where(t => t.ClinicId == clinic && t.Id == x.TypeId)
                    .Select(t => t.Name)
                    .FirstOrDefault(),
                x.EquipmentId,
                includePrices ? x.Price : null
            ))
            .ToListAsync(ct);

    // One definition for the booking page and the homepage: chosen for online booking, active, this clinic.
    private IQueryable<Service> PublishedServices(Guid clinic, IReadOnlyList<Guid> ids) =>
        db
            .Services.AsNoTracking()
            .Where(x => x.ClinicId == clinic && x.Active && ids.Contains(x.Id))
            .OrderBy(x => x.Name);

    private sealed record HomeEquipment(PublicHomeEquipment Equipment, bool HasPhoto);

    private async Task<IReadOnlyList<HomeEquipment>> ListHomeEquipmentAsync(
        Guid clinic,
        CancellationToken ct
    ) =>
        await db
            .Equipment.AsNoTracking()
            .Where(x => x.ClinicId == clinic && x.Active && x.Published)
            .OrderBy(x => x.Name)
            .ThenBy(x => x.Id)
            .Select(x => new HomeEquipment(
                new PublicHomeEquipment(x.Id, x.Name, x.PublicDescription, null, x.InMaintenance),
                db.Set<OnlineBookingPhoto>()
                    .Any(photo =>
                        photo.ClinicId == clinic
                        && photo.PractitionerId == x.Id
                        && photo.Published
                        && photo.Png != null
                    )
            ))
            .ToListAsync(ct);

    public Task<PublicProfile?> GetProfileAsync(Guid clinic, CancellationToken ct) =>
        db.PublicProfiles.SingleOrDefaultAsync(x => x.ClinicId == clinic, ct);

    public Task<bool> HasCoverPhotoAsync(Guid clinic, CancellationToken ct) =>
        db.OnlineBookingCoverPhotos.AsNoTracking().AnyAsync(p => p.ClinicId == clinic && p.Png != null, ct);

    public async Task SaveProfileAsync(
        PublicProfile profile,
        bool isNew,
        ClinicContext context,
        CancellationToken ct
    )
    {
        if (profile.ClinicId != context.ClinicId)
            throw new NotFoundException();
        if (isNew)
            db.PublicProfiles.Add(profile);
        // Technical identifiers only: the profile text never goes to the audit trail.
        db.AuditEntries.Add(
            new(
                context.ClinicId,
                context.ActorId,
                "OnlineBooking.ProfileUpdated",
                context.ClinicId,
                DateTimeOffset.UtcNow
            )
        );
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new StaleVersionException();
        }
        catch (DbUpdateException ex)
            when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Two first saves at once: the second one is stale.
            throw new StaleVersionException();
        }
    }

    public async Task<IReadOnlyList<PublicPractitioner>> ListBookablePractitionersAsync(
        Guid clinic,
        CancellationToken ct
    ) =>
        await (
            from practitioner in TeamPractitioners.Active(db, clinic).AsNoTracking()
            where
                practitioner.ClinicId == clinic
                && practitioner.Active
                && db.PractitionerAvailability.Any(a =>
                    a.ClinicId == clinic
                    && a.PractitionerId == practitioner.Id
                    && a.Enforced
                    && a.WindowsJson != "[]"
                )
                && !db.PractitionerStaffLinks.Any(link =>
                    link.ClinicId == clinic
                    && link.PractitionerId == practitioner.Id
                    && db.StaffMembers.Any(staff =>
                        staff.OrganizationId == link.OrganizationId
                        && staff.Id == link.StaffMemberId
                        && !staff.Active
                    )
                )
            orderby practitioner.Name, practitioner.Id
            select new PublicPractitioner(
                practitioner.Id,
                practitioner.Name,
                db.Set<OnlineBookingPhoto>()
                    .Any(photo =>
                        photo.ClinicId == clinic
                        && photo.PractitionerId == practitioner.Id
                        && photo.Published
                        && photo.Png != null
                    )
                    ? "/api/public/booking/"
                        + db.OnlineBookingSettings.Where(s => s.ClinicId == clinic)
                            .Select(s => s.Slug)
                            .FirstOrDefault()
                        + "/images/"
                        + practitioner.Id.ToString()
                    : null
            )
        ).ToListAsync(ct);

    public async Task<IReadOnlySet<Guid>> ListPublishedPhotoSubjectIdsAsync(
        Guid clinic,
        IReadOnlyCollection<Guid> subjectIds,
        CancellationToken ct
    )
    {
        if (subjectIds.Count == 0)
            return new HashSet<Guid>();
        var ids = await db.Set<OnlineBookingPhoto>()
            .AsNoTracking()
            .Where(photo =>
                photo.ClinicId == clinic
                && photo.Published
                && photo.Png != null
                && subjectIds.Contains(photo.PractitionerId)
            )
            .Select(photo => photo.PractitionerId)
            .ToListAsync(ct);
        return ids.ToHashSet();
    }

    public async Task<IReadOnlyList<PublicPractitioner>> ListPublishedEquipmentForBookingAsync(
        Guid clinic,
        CancellationToken ct
    ) =>
        await db
            .Equipment.AsNoTracking()
            .Where(x => x.ClinicId == clinic && x.Active && x.Published)
            .OrderBy(x => x.Name)
            .ThenBy(x => x.Id)
            .Select(x => new PublicPractitioner(
                x.Id,
                x.Name,
                db.Set<OnlineBookingPhoto>()
                    .Any(photo =>
                        photo.ClinicId == clinic
                        && photo.PractitionerId == x.Id
                        && photo.Published
                        && photo.Png != null
                    )
                    ? "/api/public/booking/"
                        + db.OnlineBookingSettings.Where(s => s.ClinicId == clinic)
                            .Select(s => s.Slug)
                            .FirstOrDefault()
                        + "/images/"
                        + x.Id.ToString()
                    : null
            ))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<PublicEquipmentAvailability>> ListPublishedEquipmentStateAsync(
        Guid clinic,
        CancellationToken ct
    ) =>
        await db
            .Equipment.AsNoTracking()
            .Where(x => x.ClinicId == clinic && x.Active && x.Published)
            .OrderBy(x => x.Name)
            .ThenBy(x => x.Id)
            .Select(x => new PublicEquipmentAvailability(
                x.Id,
                x.Name,
                db.Set<OnlineBookingPhoto>()
                    .Any(photo =>
                        photo.ClinicId == clinic
                        && photo.PractitionerId == x.Id
                        && photo.Published
                        && photo.Png != null
                    )
                    ? "/api/public/booking/"
                        + db.OnlineBookingSettings.Where(s => s.ClinicId == clinic)
                            .Select(s => s.Slug)
                            .FirstOrDefault()
                        + "/images/"
                        + x.Id.ToString()
                    : null,
                x.InMaintenance,
                null,
                null
            ))
            .ToListAsync(ct);

    public async Task<Guid> CreateUnverifiedPatientAsync(
        Guid clinic,
        string name,
        string phone,
        string? email,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        var organization = await db
            .ClinicOrganizations.Where(x => x.ClinicId == clinic)
            .Select(x => x.OrganizationId)
            .SingleAsync(ct);
        var patient = new Patient(organization, name, now, email, phone);
        db.Patients.Add(patient);
        db.AuditEntries.Add(
            new(
                clinic,
                Application.Services.OnlineBookingService.Actor,
                "Patient.CreatedOnline",
                patient.Id,
                now
            )
        );
        await db.SaveChangesAsync(ct);
        return patient.Id;
    }

    public async Task DeactivatePatientAsync(Guid patient, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var entity = await db.Patients.SingleOrDefaultAsync(x => x.Id == patient, ct);
        if (entity is null || !entity.Active)
            return;
        entity.Deactivate();
        await db.SaveChangesAsync(ct);
    }

    private static System.Linq.Expressions.Expression<
        Func<Appointment, PortalBookingRequest>
    > AsPortalBookingRequest(DateTimeOffset now) =>
        appointment => new PortalBookingRequest(
            appointment.Id,
            appointment.StartsAt,
            appointment.ServiceName,
            appointment.Practitioner.Name,
            appointment.PendingApproval
                ? appointment.ProposalStatus == AppointmentProposalStatus.Proposed
                    ? appointment.ProposalExpiresAt > now && appointment.ProposedStartsAt > now
                        ? PortalBookingStatus.Proposed
                        : PortalBookingStatus.Expired
                    : appointment.OnlineRequestExpiresAt > now
                        ? PortalBookingStatus.Pending
                        : PortalBookingStatus.Cancelled
                : appointment.Status == AppointmentStatus.Cancelled
                    ? appointment.ProposalStatus == AppointmentProposalStatus.Expired
                        ? PortalBookingStatus.Expired
                        : PortalBookingStatus.Cancelled
                    : appointment.Status == AppointmentStatus.Completed
                        ? PortalBookingStatus.Completed
                        : appointment.Status == AppointmentStatus.NoShow
                            ? PortalBookingStatus.NoShow
                            : PortalBookingStatus.Accepted,
            appointment.EndsAt,
            appointment.ServiceId,
            appointment.PractitionerId,
            appointment.PendingApproval
            && appointment.ProposalStatus == AppointmentProposalStatus.Proposed
            && (appointment.ProposalExpiresAt <= now || appointment.ProposedStartsAt <= now)
                ? AppointmentProposalStatus.Expired
                : appointment.ProposalStatus,
            appointment.ProposalVersion,
            appointment.ProposedStartsAt,
            appointment.ProposedEndsAt,
            appointment.ProposalExpiresAt
        );

    private async Task<PortalBookingRequest> ProjectPortalRequestAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        DateTimeOffset now,
        CancellationToken ct
    ) =>
        await db
            .Appointments.AsNoTracking()
            .Where(appointment =>
                appointment.ClinicId == target.ClinicId
                && appointment.OrganizationId == target.OrganizationId
                && appointment.Id == appointmentId
                && appointment.Origin == "Online"
                && appointment.PortalRequestOwnerId == ownerId
                && !appointment.Patient.IsAnonymized
            )
            .Select(AsPortalBookingRequest(now))
            .SingleOrDefaultAsync(ct)
        ?? throw new NotFoundException();

    public async Task<PortalBookingRequests> ListPortalRequestsAsync(
        PublicBookingTarget target,
        string ownerId,
        int page,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        const int pageSize = 30;
        var (_, timeZone) = await GetClinicAsync(target.ClinicId, ct);
        var preIntakeEnabled = await db
            .OnlineBookingSettings.AsNoTracking()
            .Where(s => s.ClinicId == target.ClinicId)
            .Select(s => s.PreIntakeEnabled)
            .SingleOrDefaultAsync(ct);
        var items = await db
            .Appointments.AsNoTracking()
            .Where(appointment =>
                appointment.ClinicId == target.ClinicId
                && appointment.OrganizationId == target.OrganizationId
                && appointment.Origin == "Online"
                && appointment.PortalRequestOwnerId == ownerId
                && !appointment.Patient.IsAnonymized
            )
            .OrderByDescending(appointment =>
                appointment.PendingApproval
                && appointment.ProposalStatus == AppointmentProposalStatus.Proposed
                && appointment.ProposalExpiresAt > now
                && appointment.ProposedStartsAt != null
                    ? appointment.ProposedStartsAt.Value
                    : appointment.StartsAt
            )
            .ThenByDescending(appointment => appointment.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize + 1)
            .Select(AsPortalBookingRequest(now))
            .ToListAsync(ct);

        var preIntakeStatuses = await PreIntakeStatusesAsync(
            target.ClinicId,
            items.Select(x => x.Id).ToArray(),
            ct
        );
        items = items
            .Select(x => x with { PreIntakeStatus = preIntakeStatuses.GetValueOrDefault(x.Id) })
            .ToList();

        return new(timeZone, items.Take(pageSize).ToArray(), items.Count > pageSize, preIntakeEnabled);
    }

    public async Task<IReadOnlyList<PortalSessionPackView>> ListPortalPacksAsync(
        PublicBookingTarget target,
        string ownerId,
        string verifiedEmail,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        // The portal owner reaches a patient only through the requests it submitted AND the mailbox
        // proven by the redeemed link: staff approval can reassign the appointment to another patient
        // record, so that record must still carry the same verified email. Contact data never links.
        var patientIds = await db
            .Appointments.AsNoTracking()
            .Where(appointment =>
                appointment.ClinicId == target.ClinicId
                && appointment.OrganizationId == target.OrganizationId
                && appointment.Origin == "Online"
                && appointment.PortalRequestOwnerId == ownerId
                && appointment.Patient.OrganizationId == target.OrganizationId
                && appointment.Patient.Active
                && !appointment.Patient.IsAnonymized
                && appointment.Patient.Email != null
                && appointment.Patient.Email.Trim().ToLower() == verifiedEmail
            )
            .Select(appointment => appointment.PatientId)
            .Distinct()
            .ToListAsync(ct);
        if (patientIds.Count == 0)
            return [];

        var packs = await db
            .PatientSessionPacks.AsNoTracking()
            .Where(pack =>
                pack.ClinicId == target.ClinicId
                && patientIds.Contains(pack.PatientId)
                && pack.VoidedAtUtc == null
                && pack.RemainingSessions > 0
                && (pack.ExpiresAtUtc == null || pack.ExpiresAtUtc > now)
            )
            // Soonest expiry first, packs without expiry last; ties by name for a stable order.
            .OrderBy(pack => pack.ExpiresAtUtc == null)
            .ThenBy(pack => pack.ExpiresAtUtc)
            .ThenBy(pack => pack.Name)
            .ThenBy(pack => pack.Id)
            .Select(pack => new
            {
                pack.Id,
                pack.Name,
                pack.ServiceId,
                pack.GrantedSessions,
                pack.RemainingSessions,
                pack.ExpiresAtUtc,
            })
            .ToListAsync(ct);

        var serviceIds = packs
            .Where(pack => pack.ServiceId.HasValue)
            .Select(pack => pack.ServiceId!.Value)
            .Distinct()
            .ToList();
        var serviceNames =
            serviceIds.Count == 0
                ? new Dictionary<Guid, string>()
                : await db
                    .Services.AsNoTracking()
                    .Where(service => service.ClinicId == target.ClinicId && serviceIds.Contains(service.Id))
                    .ToDictionaryAsync(service => service.Id, service => service.Name, ct);

        var expiringBefore = now.AddDays(14);
        return packs
            .Select(pack => new PortalSessionPackView(
                pack.Id,
                pack.Name,
                pack.ServiceId,
                pack.ServiceId is { } service ? serviceNames.GetValueOrDefault(service) : null,
                pack.GrantedSessions,
                pack.RemainingSessions,
                pack.ExpiresAtUtc,
                pack.ExpiresAtUtc is { } expires && expires <= expiringBefore
            ))
            .ToList();
    }

    private async Task<Dictionary<Guid, PortalPreIntakeStatus>> PreIntakeStatusesAsync(
        Guid clinicId,
        Guid[] appointmentIds,
        CancellationToken ct
    )
    {
        if (appointmentIds.Length == 0)
            return [];
        var rows = await db
            .AppointmentPreIntakes.AsNoTracking()
            .Where(x => x.ClinicId == clinicId && appointmentIds.Contains(x.AppointmentId))
            .Select(x => new { x.AppointmentId, x.Status })
            .ToListAsync(ct);
        return rows.ToDictionary(
            x => x.AppointmentId,
            x =>
                x.Status == PreIntakeStatus.Submitted ? PortalPreIntakeStatus.Submitted
                : x.Status == PreIntakeStatus.Revoked ? PortalPreIntakeStatus.Revoked
                : PortalPreIntakeStatus.None
        );
    }

    public Task<PortalOwnContact?> GetPortalOwnContactAsync(
        PublicBookingTarget target,
        string ownerId,
        CancellationToken ct
    )
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        return db
            .Appointments.AsNoTracking()
            .Where(appointment =>
                appointment.ClinicId == target.ClinicId
                && appointment.OrganizationId == target.OrganizationId
                && appointment.Origin == "Online"
                && appointment.PortalRequestOwnerId == ownerId
                // Only an unexpired unverified request; an approval may have switched the patient.
                && appointment.PendingApproval
                && (
                    appointment.ProposalStatus == AppointmentProposalStatus.Proposed
                        ? appointment.ProposalExpiresAt > now
                        : appointment.OnlineRequestExpiresAt > now
                )
                && appointment.Patient.OrganizationId == target.OrganizationId
                && appointment.Patient.Active
                && !appointment.Patient.IsAnonymized
            )
            .OrderByDescending(appointment => appointment.OnlineRequestExpiresAt)
            .ThenByDescending(appointment => appointment.StartsAt)
            .ThenByDescending(appointment => appointment.Id)
            .Select(appointment => new PortalOwnContact(appointment.Patient.Name, appointment.Patient.Phone))
            .FirstOrDefaultAsync(ct);
    }

    public Task<OnlineRequestSlotTarget?> GetProposalSlotTargetAsync(
        Guid clinic,
        Guid appointmentId,
        CancellationToken ct
    ) =>
        db
            .Appointments.AsNoTracking()
            .Where(x => x.ClinicId == clinic && x.Id == appointmentId)
            .Select(x => new OnlineRequestSlotTarget(
                x.ServiceId,
                x.PractitionerId,
                x.EquipmentId,
                x.PendingApproval,
                x.Status,
                x.Origin,
                x.PortalRequestOwnerId != null,
                x.Patient.Active,
                x.Patient.IsAnonymized,
                x.ProposalStatus == AppointmentProposalStatus.Proposed
                    ? x.ProposalExpiresAt
                    : x.OnlineRequestExpiresAt
            ))
            .SingleOrDefaultAsync(ct);

    public async Task<PendingOnlineRequest> ProposeAsync(
        ClinicContext context,
        Guid appointmentId,
        int version,
        DateTimeOffset proposedStart,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        var utcStart = proposedStart.ToUniversalTime();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var resources =
            await db
                .Appointments.AsNoTracking()
                .Where(x => x.ClinicId == context.ClinicId && x.Id == appointmentId)
                .Select(x => new
                {
                    x.PractitionerId,
                    x.ServiceId,
                    x.EquipmentId,
                    x.PatientId,
                })
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();

        // Global lock order: practitioner -> service -> equipment -> staff -> patient.
        await AvailabilityRepository.LockAsync(db, context.ClinicId, resources.PractitionerId, ct);
        await AvailabilityRepository.LockServiceAsync(db, context.ClinicId, resources.ServiceId, ct);
        await AvailabilityRepository.LockEquipmentAsync(db, context.ClinicId, resources.EquipmentId, ct);
        var staff = await StaffConcurrency.ResolveAndLockAsync(
            db,
            context.ClinicId,
            resources.PractitionerId,
            ct
        );
        await AvailabilityRepository.LockPatientAsync(db, context.ClinicId, resources.PatientId, ct);
        now = FreshNow(now);

        var appointment =
            await db.Appointments.SingleOrDefaultAsync(
                x => x.ClinicId == context.ClinicId && x.Id == appointmentId,
                ct
            ) ?? throw new NotFoundException();
        var patient =
            await db
                .Patients.AsNoTracking()
                .SingleOrDefaultAsync(
                    x => x.OrganizationId == appointment.OrganizationId && x.Id == appointment.PatientId,
                    ct
                )
            ?? throw new NotFoundException();

        var effectiveExpiresAt = appointment.EffectiveRequestExpiresAt;
        if (
            (appointment.PendingApproval && effectiveExpiresAt <= now)
            || appointment.ProposalStatus == AppointmentProposalStatus.Expired
        )
            throw new ConflictException(
                "Este pedido expirou. Contacte o cliente para combinar outro horário."
            );
        if (appointment.Version != version)
            throw new StaleVersionException();
        if (
            appointment.Origin != "Online"
            || !appointment.PendingApproval
            || appointment.Status != AppointmentStatus.Scheduled
        )
            throw new ConflictException("Este pedido já não aceita contrapropostas.");
        if (string.IsNullOrWhiteSpace(appointment.PortalRequestOwnerId) || patient.IsAnonymized)
            throw new ConflictException(
                "Apenas pedidos associados à Área de cliente aceitam contrapropostas."
            );
        if (!patient.Active)
            throw new ConflictException("O cliente encontra-se inativo ou anonimizado.");

        var settings = await db
            .OnlineBookingSettings.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ClinicId == context.ClinicId, ct);
        if (settings is null || !settings.Enabled)
            throw new ConflictException("A marcação online não está ativa neste gabinete.");
        if (!settings.ServiceIds.Contains(appointment.ServiceId))
            throw new ConflictException("Este serviço já não está disponível para marcação online.");

        var earliest = now.AddHours(settings.MinNoticeHours);
        var latest = now.AddDays(settings.MaxDaysAhead);
        if (utcStart < earliest || utcStart > latest)
            throw new ConflictException("Esse horário está fora da janela configurada para marcação online.");

        var service = await db
            .Services.AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.ClinicId == context.ClinicId && x.Id == appointment.ServiceId && x.Active,
                ct
            );
        if (service is null)
            throw new ConflictException("Este serviço já não está ativo.");
        if (service.EquipmentId != appointment.EquipmentId)
            throw new ConflictException("A máquina associada a este serviço foi alterada.");
        var utcEnd = utcStart.AddMinutes(service.DurationMinutes);

        await EquipmentBooking.GetCleanupMinutesAsync(db, context.ClinicId, appointment.EquipmentId, ct);
        if (
            !await TeamPractitioners
                .Active(db, context.ClinicId)
                .AnyAsync(x => x.Id == appointment.PractitionerId, ct)
        )
            throw new ConflictException("O profissional já não está disponível para marcação online.");
        if (staff is { Active: false })
            throw new ConflictException("O colaborador está inativo.");
        if (
            !await db.PractitionerAvailability.AnyAsync(
                x =>
                    x.ClinicId == context.ClinicId
                    && x.PractitionerId == appointment.PractitionerId
                    && x.Enforced
                    && x.WindowsJson != "[]",
                ct
            )
        )
            throw new ConflictException("O profissional não tem horário publicado para marcação online.");

        await EnsurePublishedSlotAvailableAsync(context.ClinicId, appointment, utcStart, utcEnd, ct);
        if (
            await db
                .Appointments.AsNoTracking()
                .AnyAsync(
                    x =>
                        !x.PendingApproval
                        && x.OrganizationId == appointment.OrganizationId
                        && x.PatientId == appointment.PatientId
                        && x.Id != appointment.Id
                        && (
                            x.Status == AppointmentStatus.Scheduled
                            || x.Status == AppointmentStatus.Confirmed
                            || x.Status == AppointmentStatus.Completed
                        )
                        && x.StartsAt < utcEnd
                        && x.EndsAt > utcStart,
                    ct
                )
        )
            throw new ConflictException("Este cliente já tem outra marcação neste horário na organização.");

        var isReplacement = appointment.ProposalStatus == AppointmentProposalStatus.Proposed;
        appointment.ProposeAlternative(utcStart, utcEnd, now);
        db.AuditEntries.Add(
            new(
                context.ClinicId,
                context.ActorId,
                isReplacement ? "Appointment.ProposalReplaced" : "Appointment.Proposed",
                appointment.Id,
                now
            )
        );
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new StaleVersionException();
        }

        var item = await ProjectPendingSingleAsync(context.ClinicId, appointment.Id, ct);
        return (await WithPossibleDuplicatesAsync(context.ClinicId, [item], ct))[0];
    }

    public async Task<PortalBookingRequest> AcceptProposalAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        int proposalVersion,
        DateTimeOffset now,
        Func<CancellationToken, Task<bool>> isLicensed,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await RequireActiveEstablishmentAsync(target.ClinicId, ct);
        var resources = await db
            .Appointments.AsNoTracking()
            .Where(x =>
                x.ClinicId == target.ClinicId
                && x.OrganizationId == target.OrganizationId
                && x.Id == appointmentId
                && x.Origin == "Online"
            )
            .Select(x => new
            {
                x.PractitionerId,
                x.ServiceId,
                x.EquipmentId,
                x.PatientId,
                x.PortalRequestOwnerId,
            })
            .SingleOrDefaultAsync(ct);
        if (resources is null || resources.PortalRequestOwnerId != ownerId)
            throw new NotFoundException();

        // Global lock order: practitioner -> service -> equipment -> staff -> patient.
        // Never lock the appointment row before the patient lock (anonymization locks patient first).
        await AvailabilityRepository.LockAsync(db, target.ClinicId, resources.PractitionerId, ct);
        await AvailabilityRepository.LockServiceAsync(db, target.ClinicId, resources.ServiceId, ct);
        await AvailabilityRepository.LockEquipmentAsync(db, target.ClinicId, resources.EquipmentId, ct);
        var staff = await StaffConcurrency.ResolveAndLockAsync(
            db,
            target.ClinicId,
            resources.PractitionerId,
            ct
        );
        await AvailabilityRepository.LockPatientAsync(db, target.ClinicId, resources.PatientId, ct);
        now = FreshNow(now);

        // Revalidate ownership, anonymization, license and page state under locks.
        var appointment = await db.Appointments.SingleOrDefaultAsync(
            x =>
                x.ClinicId == target.ClinicId
                && x.OrganizationId == target.OrganizationId
                && x.Id == appointmentId
                && x.Origin == "Online",
            ct
        );
        if (appointment is null || appointment.PortalRequestOwnerId != ownerId)
            throw new NotFoundException();
        var patient = await db
            .Patients.AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.OrganizationId == target.OrganizationId && x.Id == appointment.PatientId,
                ct
            );
        if (patient is null || patient.IsAnonymized)
            throw new NotFoundException();
        if (!await isLicensed(ct))
            throw new NotFoundException();
        var settings = await db
            .OnlineBookingSettings.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ClinicId == target.ClinicId, ct);
        if (settings is null || !settings.Enabled)
            throw new NotFoundException();

        // Idempotent replay for the same owner and proposal version already accepted.
        if (
            appointment.ProposalStatus == AppointmentProposalStatus.Accepted
            && appointment.ProposalVersion == proposalVersion
            && appointment.ProposalActor == "Patient"
            && !appointment.PendingApproval
        )
        {
            var replayed = await ProjectPortalRequestAsync(target, ownerId, appointment.Id, now, ct);
            await transaction.CommitAsync(ct);
            return replayed;
        }

        if (
            !appointment.PendingApproval
            || appointment.Status != AppointmentStatus.Scheduled
            || appointment.ProposalStatus != AppointmentProposalStatus.Proposed
        )
            throw new ConflictException("Esta proposta já não pode ser aceite.");
        if (appointment.ProposalVersion != proposalVersion)
            throw new ConflictException("Esta proposta foi substituída por outra mais recente.");
        if (
            !appointment.ProposedStartsAt.HasValue
            || !appointment.ProposedEndsAt.HasValue
            || !appointment.ProposalExpiresAt.HasValue
        )
            throw new ConflictException("Esta proposta já não pode ser aceite.");
        var proposedStart = appointment.ProposedStartsAt.Value;
        var proposedEnd = appointment.ProposedEndsAt.Value;
        if (appointment.ProposalExpiresAt.Value <= now || proposedStart <= now)
            throw new ConflictException("O prazo desta proposta terminou.");
        if (!patient.Active)
            throw new ConflictException("A ficha do cliente encontra-se inativa.");

        if (!settings.ServiceIds.Contains(appointment.ServiceId))
            throw new ConflictException("Este serviço já não está disponível para marcação online.");
        var service = await db
            .Services.AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.ClinicId == target.ClinicId && x.Id == appointment.ServiceId && x.Active,
                ct
            );
        if (service is null)
            throw new ConflictException("Este serviço já não está ativo.");
        if (service.EquipmentId != appointment.EquipmentId)
            throw new ConflictException("As condições do serviço foram alteradas. Escolha outro horário.");
        if (proposedEnd - proposedStart != TimeSpan.FromMinutes(service.DurationMinutes))
            throw new ConflictException("A duração do serviço foi alterada. Escolha outro horário.");
        var cleanupMinutes = await EquipmentBooking.GetCleanupMinutesAsync(
            db,
            target.ClinicId,
            appointment.EquipmentId,
            ct
        );
        if (
            !await TeamPractitioners
                .Active(db, target.ClinicId)
                .AnyAsync(x => x.Id == appointment.PractitionerId, ct)
        )
            throw new ConflictException("O profissional já não está disponível para marcação online.");
        if (staff is not null)
        {
            if (!staff.Active)
                throw new ConflictException("O colaborador está inativo.");
            appointment.AssignStaff(staff.OrganizationId, staff.Id);
        }
        if (
            !await db.PractitionerAvailability.AnyAsync(
                x =>
                    x.ClinicId == target.ClinicId
                    && x.PractitionerId == appointment.PractitionerId
                    && x.Enforced
                    && x.WindowsJson != "[]",
                ct
            )
        )
            throw new ConflictException("A disponibilidade publicada mudou. Escolha outro horário.");

        await EnsurePublishedSlotAvailableAsync(target.ClinicId, appointment, proposedStart, proposedEnd, ct);

        now = FreshNow(now);
        if (appointment.ProposalExpiresAt.Value <= now || proposedStart <= now)
            throw new ConflictException("O prazo desta proposta terminou.");
        appointment.AcceptProposal(proposalVersion, now);
        appointment.SetEquipmentCleanup(cleanupMinutes);
        if (staff is not null)
        {
            await StaffConcurrency.EnsureAvailableAsync(db, appointment, staff, ct);
            now = FreshNow(now);
            if (appointment.ProposalExpiresAt.Value <= now || proposedStart <= now)
                throw new ConflictException("O prazo desta proposta terminou.");
        }
        db.AuditEntries.Add(
            new(target.ClinicId, ownerId, "Appointment.ProposalAccepted", appointment.Id, now)
        );
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("Esta proposta foi alterada concorrentemente. Atualize o estado.");
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23P01" })
        {
            throw new ConflictException(ProposalConflictMessage(ex));
        }

        // Project while still holding the patient lock so concurrent anonymization cannot race post-commit.
        var accepted = await ProjectPortalRequestAsync(target, ownerId, appointment.Id, now, ct);
        await transaction.CommitAsync(ct);
        return accepted;
    }

    public async Task<PortalBookingRequest> DeclineProposalAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        int proposalVersion,
        DateTimeOffset now,
        Func<CancellationToken, Task<bool>> isLicensed,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var resources = await db
            .Appointments.AsNoTracking()
            .Where(x =>
                x.ClinicId == target.ClinicId
                && x.OrganizationId == target.OrganizationId
                && x.Id == appointmentId
                && x.Origin == "Online"
            )
            .Select(x => new
            {
                x.PractitionerId,
                x.PatientId,
                x.PortalRequestOwnerId,
            })
            .SingleOrDefaultAsync(ct);
        if (resources is null || resources.PortalRequestOwnerId != ownerId)
            throw new NotFoundException();

        // Global lock order: practitioner -> patient. Never lock the appointment row before patient lock.
        await AvailabilityRepository.LockAsync(db, target.ClinicId, resources.PractitionerId, ct);
        await AvailabilityRepository.LockPatientAsync(db, target.ClinicId, resources.PatientId, ct);
        now = FreshNow(now);

        var appointment = await db
            .Appointments.AsNoTracking()
            .Where(x =>
                x.ClinicId == target.ClinicId
                && x.OrganizationId == target.OrganizationId
                && x.Id == appointmentId
                && x.Origin == "Online"
            )
            .Select(x => new
            {
                x.Id,
                x.PatientId,
                x.PortalRequestOwnerId,
                x.PendingApproval,
                x.Status,
                x.Version,
                x.ProposalStatus,
                x.ProposalVersion,
                x.ProposalExpiresAt,
                x.ProposalActor,
            })
            .SingleOrDefaultAsync(ct);
        if (appointment is null || appointment.PortalRequestOwnerId != ownerId)
            throw new NotFoundException();
        var patient = await db
            .Patients.AsNoTracking()
            .Where(x => x.OrganizationId == target.OrganizationId && x.Id == appointment.PatientId)
            .Select(x => new { x.IsAnonymized })
            .SingleOrDefaultAsync(ct);
        if (patient is null || patient.IsAnonymized)
            throw new NotFoundException();
        if (!await isLicensed(ct))
            throw new NotFoundException();
        var publicAccess = await (
            from settings in db.OnlineBookingSettings.AsNoTracking()
            join profile in db.PublicProfiles.AsNoTracking()
                on settings.ClinicId equals profile.ClinicId
                into profiles
            from profile in profiles.DefaultIfEmpty()
            where
                settings.ClinicId == target.ClinicId
                && (settings.Enabled || (profile != null && profile.PagePublished == true))
            select settings.ClinicId
        ).AnyAsync(ct);
        if (!publicAccess)
            throw new NotFoundException();

        // Idempotent replay only when this owner already declined this exact version.
        if (
            appointment.ProposalStatus == AppointmentProposalStatus.Declined
            && appointment.ProposalVersion == proposalVersion
            && appointment.ProposalActor == "Patient"
            && !appointment.PendingApproval
            && appointment.Status == AppointmentStatus.Cancelled
        )
        {
            var replayed = await ProjectPortalRequestAsync(target, ownerId, appointment.Id, now, ct);
            await transaction.CommitAsync(ct);
            return replayed;
        }

        if (
            !appointment.PendingApproval
            || appointment.Status != AppointmentStatus.Scheduled
            || appointment.ProposalStatus != AppointmentProposalStatus.Proposed
        )
            throw new ConflictException("Esta proposta já não pode ser recusada.");
        if (appointment.ProposalVersion != proposalVersion)
            throw new ConflictException("Esta proposta foi substituída por outra mais recente.");
        now = FreshNow(now);
        if (!appointment.ProposalExpiresAt.HasValue || appointment.ProposalExpiresAt.Value <= now)
            throw new ConflictException("O prazo desta proposta terminou.");

        // Conditional bulk update avoids EF cancellation notification hooks and arbitrates expiry races.
        var updated = await db
            .Appointments.Where(x =>
                x.ClinicId == target.ClinicId
                && x.OrganizationId == target.OrganizationId
                && x.Id == appointmentId
                && x.PortalRequestOwnerId == ownerId
                && x.PendingApproval
                && x.Status == AppointmentStatus.Scheduled
                && x.ProposalStatus == AppointmentProposalStatus.Proposed
                && x.ProposalVersion == proposalVersion
                && x.ProposalExpiresAt > now
                && x.Version == appointment.Version
            )
            .ExecuteUpdateAsync(
                set =>
                    set.SetProperty(x => x.PendingApproval, false)
                        .SetProperty(x => x.Status, AppointmentStatus.Cancelled)
                        .SetProperty(x => x.ProposalStatus, AppointmentProposalStatus.Declined)
                        .SetProperty(x => x.ProposalActor, "Patient")
                        .SetProperty(x => x.Version, x => x.Version + 1),
                ct
            );
        if (updated != 1)
            throw new ConflictException("Esta proposta foi alterada concorrentemente ou expirou.");

        db.AuditEntries.Add(
            new(target.ClinicId, ownerId, "Appointment.ProposalDeclined", appointmentId, now)
        );
        await db.SaveChangesAsync(ct);
        // Project while still holding the patient lock so concurrent anonymization cannot race post-commit.
        var declined = await ProjectPortalRequestAsync(target, ownerId, appointmentId, now, ct);
        await transaction.CommitAsync(ct);
        return declined;
    }

    private async Task EnsurePublishedSlotAvailableAsync(
        Guid clinic,
        Appointment appointment,
        DateTimeOffset start,
        DateTimeOffset end,
        CancellationToken ct
    )
    {
        SlotSearchResult result;
        try
        {
            result = await Slots.SearchForAppointmentAsync(
                clinic,
                appointment,
                start,
                end,
                OnlineBookingService.StepMinutes,
                ct
            );
        }
        catch (NotFoundException)
        {
            throw new ConflictException("Este horário deixou de estar disponível. Escolha outro.");
        }
        if (!result.Items.Any(slot => slot.StartsAt == start && slot.EndsAt == end))
            throw new ConflictException("Esse horário acabou de ser ocupado ou deixou de estar disponível.");
    }

    private static string ProposalConflictMessage(DbUpdateException exception) =>
        (exception.InnerException as PostgresException)?.ConstraintName switch
        {
            "appointment_patient_overlap" =>
                "Já tem outra marcação neste horário na organização. Escolha outro horário.",
            "appointment_practitioner_overlap" or "appointment_staff_overlap" =>
                "Este horário acabou de ser ocupado. Escolha outro horário.",
            "appointment_equipment_overlap" => "A máquina deste serviço já está ocupada neste horário.",
            _ => "Este horário acabou de ser ocupado. Escolha outro horário.",
        };

    private async Task<PendingOnlineRequest> ProjectPendingSingleAsync(
        Guid clinic,
        Guid appointmentId,
        CancellationToken ct
    ) =>
        await (
            from appointment in db.Appointments.AsNoTracking()
            join patient in db.Patients.AsNoTracking()
                on new { appointment.OrganizationId, Id = appointment.PatientId } equals new
                {
                    patient.OrganizationId,
                    patient.Id,
                }
            join practitioner in db.Practitioners.AsNoTracking()
                on new { appointment.ClinicId, Id = appointment.PractitionerId } equals new
                {
                    practitioner.ClinicId,
                    practitioner.Id,
                }
            where appointment.ClinicId == clinic && appointment.Id == appointmentId
            select new PendingOnlineRequest(
                appointment.Id,
                appointment.Version,
                appointment.StartsAt,
                appointment.EndsAt,
                patient.Id,
                patient.Name,
                patient.Phone,
                patient.Email,
                appointment.ServiceName,
                practitioner.Name,
                null,
                appointment.PortalRequestOwnerId != null && patient.Active && !patient.IsAnonymized,
                appointment.ProposalStatus,
                appointment.ProposalVersion,
                appointment.ProposedStartsAt,
                appointment.ProposedEndsAt,
                appointment.ProposalExpiresAt
            )
        ).SingleAsync(ct);

    public async Task<IReadOnlyList<PendingOnlineRequest>> ListPendingAsync(
        Guid clinic,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        var pending = await (
            from appointment in db.Appointments.AsNoTracking()
            join patient in db.Patients.AsNoTracking()
                on new { appointment.OrganizationId, Id = appointment.PatientId } equals new
                {
                    patient.OrganizationId,
                    patient.Id,
                }
            join practitioner in db.Practitioners.AsNoTracking()
                on new { appointment.ClinicId, Id = appointment.PractitionerId } equals new
                {
                    practitioner.ClinicId,
                    practitioner.Id,
                }
            where
                appointment.ClinicId == clinic
                && appointment.PendingApproval
                && appointment.Status == AppointmentStatus.Scheduled
                && (
                    appointment.ProposalStatus == AppointmentProposalStatus.Proposed
                        ? appointment.ProposalExpiresAt > now && appointment.ProposedEndsAt > now
                        : appointment.OnlineRequestExpiresAt > now
                            && appointment.EndsAt > now
                            && appointment.StartsAt
                                > now.AddMinutes(-GabineteFlow.Domain.Rules.MaxDurationMinutes)
                )
            orderby appointment.ProposalStatus == AppointmentProposalStatus.Proposed
            && appointment.ProposedStartsAt != null
                ? appointment.ProposedStartsAt.Value
                : appointment.StartsAt, appointment.Id
            select new PendingOnlineRequest(
                appointment.Id,
                appointment.Version,
                appointment.StartsAt,
                appointment.EndsAt,
                patient.Id,
                patient.Name,
                patient.Phone,
                patient.Email,
                appointment.ServiceName,
                practitioner.Name,
                null,
                appointment.PortalRequestOwnerId != null && patient.Active && !patient.IsAnonymized,
                appointment.ProposalStatus,
                appointment.ProposalVersion,
                appointment.ProposedStartsAt,
                appointment.ProposedEndsAt,
                appointment.ProposalExpiresAt
            )
        )
            .Take(200)
            .ToListAsync(ct);
        return await WithPossibleDuplicatesAsync(clinic, pending, ct);
    }

    // Only suggestions for the reception: the request stays on its own record until a person chooses.
    private async Task<IReadOnlyList<PendingOnlineRequest>> WithPossibleDuplicatesAsync(
        Guid clinic,
        List<PendingOnlineRequest> pending,
        CancellationToken ct
    )
    {
        if (pending.Count == 0)
            return pending;
        var organization = await db
            .ClinicOrganizations.Where(x => x.ClinicId == clinic)
            .Select(x => x.OrganizationId)
            .SingleAsync(ct);
        var own = pending.Select(x => x.PatientId).ToList();
        var phones = pending.SelectMany(x => PhoneForms(x.PatientPhone)).Distinct().ToList();
        var emails = pending
            .Where(x => x.PatientEmail is not null)
            .Select(x => x.PatientEmail!.ToLowerInvariant())
            .Distinct()
            .ToList();
        var candidates = await db
            .Patients.AsNoTracking()
            .Where(p =>
                p.OrganizationId == organization
                && p.Active
                && !own.Contains(p.Id)
                && (
                    (p.Phone != null && phones.Contains(p.Phone))
                    || (p.Email != null && emails.Contains(p.Email.ToLower()))
                )
            )
            .OrderBy(p => p.Name)
            .Take(200)
            .Select(p => new PossibleDuplicate(p.Id, p.Name, p.Phone, p.Email))
            .ToListAsync(ct);
        return pending
            .Select(request =>
                request with
                {
                    PossibleDuplicates = candidates
                        .Where(c =>
                            PhoneForms(request.PatientPhone).Contains(c.Phone)
                            || (
                                request.PatientEmail is not null
                                && string.Equals(
                                    request.PatientEmail,
                                    c.Email,
                                    StringComparison.OrdinalIgnoreCase
                                )
                            )
                        )
                        .Take(5)
                        .ToList(),
                }
            )
            .ToList();
    }

    private static string[] PhoneForms(string? phone)
    {
        var compact = string.Concat((phone ?? "").Where(c => char.IsAsciiDigit(c) || c == '+'));
        if (compact.StartsWith("00", StringComparison.Ordinal))
            compact = "+" + compact[2..];
        var local =
            compact.Length == 9 && compact.All(char.IsAsciiDigit) ? compact
            : compact.StartsWith("+351", StringComparison.Ordinal) && compact.Length == 13 ? compact[4..]
            : null;
        if (local is not null)
            return [local, "+351" + local, "351" + local, "00351" + local];
        // Never match an international contact by its last nine digits alone.
        return compact.StartsWith('+') && compact.Length is >= 10 and <= 16
            ? [compact, "00" + compact[1..]]
            : [];
    }

    public Task<int> CountPendingByPhoneAsync(
        Guid clinic,
        string phone,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        var forms = PhoneForms(phone);
        return (
            from appointment in db.Appointments.AsNoTracking()
            join patient in db.Patients.AsNoTracking()
                on new { appointment.OrganizationId, Id = appointment.PatientId } equals new
                {
                    patient.OrganizationId,
                    patient.Id,
                }
            where
                appointment.ClinicId == clinic
                && appointment.PendingApproval
                && appointment.Status == AppointmentStatus.Scheduled
                && (
                    appointment.ProposalStatus == AppointmentProposalStatus.Proposed
                        ? appointment.ProposalExpiresAt > now && appointment.ProposedEndsAt > now
                        : appointment.OnlineRequestExpiresAt > now
                            && appointment.EndsAt > now
                            && appointment.StartsAt
                                > now.AddMinutes(-GabineteFlow.Domain.Rules.MaxDurationMinutes)
                )
                && patient.Phone != null
                && forms.Contains(patient.Phone)
            select appointment.Id
        ).CountAsync(ct);
    }

    // Pre-intake (RGPD art. 9): the patient owns the row through PortalRequestOwnerId; every read and write
    // re-verifies clinic, organization, owner and patient anonymization, and mutations run under the patient lock.

    private sealed record PortalPreIntakeStub(
        Guid PatientId,
        bool PatientAnonymized,
        bool PatientActive,
        bool PendingApproval,
        AppointmentStatus Status,
        DateTimeOffset StartsAt
    );

    private Task<PortalPreIntakeStub?> PortalPreIntakeStubAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        CancellationToken ct
    ) =>
        db
            .Appointments.AsNoTracking()
            .Where(a =>
                a.ClinicId == target.ClinicId
                && a.OrganizationId == target.OrganizationId
                && a.Id == appointmentId
                && a.Origin == "Online"
                && a.PortalRequestOwnerId == ownerId
            )
            .Select(a => new PortalPreIntakeStub(
                a.PatientId,
                a.Patient.IsAnonymized,
                a.Patient.Active,
                a.PendingApproval,
                a.Status,
                a.StartsAt
            ))
            .SingleOrDefaultAsync(ct);

    private static PortalPreIntakeView ToPortalView(
        AppointmentPreIntake preIntake,
        PortalPreIntakeStub appointment,
        bool preIntakeEnabled,
        DateTimeOffset now
    ) =>
        new(
            preIntake.AppointmentId,
            preIntake.Status.ToString(),
            preIntake.MainReason,
            preIntake.AllergiesOrContraindications,
            preIntake.CurrentMedicationOrConditions,
            preIntake.AdditionalNotes,
            preIntake.ConsentAcceptedAtUtc,
            preIntake.ConsentVersion,
            preIntake.ConsentRevokedAtUtc,
            preIntake.UpdatedAtUtc,
            preIntake.Version,
            preIntake.Status == PreIntakeStatus.Submitted
                && preIntakeEnabled
                && !appointment.PendingApproval
                && appointment.Status is AppointmentStatus.Scheduled or AppointmentStatus.Confirmed
                && appointment.StartsAt > now
                && appointment.PatientActive,
            preIntake.Status == PreIntakeStatus.Submitted
        );

    private async Task<bool> PreIntakeEnabledAsync(Guid clinicId, CancellationToken ct) =>
        await db
            .OnlineBookingSettings.AsNoTracking()
            .Where(s => s.ClinicId == clinicId)
            .Select(s => s.PreIntakeEnabled)
            .SingleOrDefaultAsync(ct);

    public async Task<PortalPreIntakeView?> GetPortalPreIntakeAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        var appointment = await PortalPreIntakeStubAsync(target, ownerId, appointmentId, ct);
        if (appointment is null || appointment.PatientAnonymized)
            throw new NotFoundException();
        var preIntake = await db
            .AppointmentPreIntakes.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ClinicId == target.ClinicId && x.AppointmentId == appointmentId, ct);
        if (preIntake is null)
            return null;
        return ToPortalView(preIntake, appointment, await PreIntakeEnabledAsync(target.ClinicId, ct), now);
    }

    public async Task<PortalPreIntakeView> SavePortalPreIntakeAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        SavePortalPreIntakeRequest request,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        if (!request.ConsentAccepted)
            throw new DomainException("Aceite o tratamento dos dados de saúde para enviar a pré-ficha.");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await RequireActiveEstablishmentAsync(target.ClinicId, ct);
        var stub = await PortalPreIntakeStubAsync(target, ownerId, appointmentId, ct);
        if (stub is null || stub.PatientAnonymized)
            throw new NotFoundException();
        // Global lock order: the patient lock precedes any appointment/pre-intake row read or write.
        await AvailabilityRepository.LockPatientAsync(db, target.ClinicId, stub.PatientId, ct);
        now = FreshNow(now);

        var appointment = await db.Appointments.SingleOrDefaultAsync(
            a =>
                a.ClinicId == target.ClinicId
                && a.OrganizationId == target.OrganizationId
                && a.Id == appointmentId
                && a.Origin == "Online",
            ct
        );
        if (appointment is null || appointment.PortalRequestOwnerId != ownerId)
            throw new NotFoundException();
        var patient = await db.Patients.SingleOrDefaultAsync(
            p => p.OrganizationId == target.OrganizationId && p.Id == appointment.PatientId,
            ct
        );
        if (patient is null || patient.IsAnonymized)
            throw new NotFoundException();
        var settings = await db
            .OnlineBookingSettings.AsNoTracking()
            .SingleOrDefaultAsync(s => s.ClinicId == target.ClinicId, ct);
        if (
            settings?.PreIntakeEnabled != true
            || appointment.PendingApproval
            || appointment.Status is not (AppointmentStatus.Scheduled or AppointmentStatus.Confirmed)
            || appointment.StartsAt <= now
            || !patient.Active
        )
            throw new ConflictException("A pré-ficha já não pode ser alterada neste momento.");

        var preIntake = await db.AppointmentPreIntakes.SingleOrDefaultAsync(
            x => x.ClinicId == target.ClinicId && x.AppointmentId == appointmentId,
            ct
        );
        var isNew = preIntake is null;
        if (preIntake is not null && preIntake.Version != request.Version)
            throw new StaleVersionException();
        if (preIntake is null)
        {
            preIntake = new AppointmentPreIntake(
                target.ClinicId,
                target.OrganizationId,
                appointmentId,
                appointment.PatientId,
                ownerId
            );
            db.AppointmentPreIntakes.Add(preIntake);
            preIntake.Submit(
                request.MainReason,
                request.AllergiesOrContraindications,
                request.CurrentMedicationOrConditions,
                request.AdditionalNotes,
                now
            );
        }
        else
        {
            preIntake.Update(
                request.MainReason,
                request.AllergiesOrContraindications,
                request.CurrentMedicationOrConditions,
                request.AdditionalNotes,
                now
            );
        }
        // Audit carries identifiers only: clinical content never reaches the audit trail.
        db.AuditEntries.Add(
            new(
                target.ClinicId,
                ownerId,
                isNew ? "PreIntake.Submitted" : "PreIntake.Updated",
                preIntake.Id,
                now
            )
        );
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new StaleVersionException();
        }
        catch (DbUpdateException ex)
            when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new ConflictException("Já existe uma pré-ficha para esta marcação.");
        }
        var view = ToPortalView(
            preIntake,
            new PortalPreIntakeStub(
                appointment.PatientId,
                false,
                patient.Active,
                appointment.PendingApproval,
                appointment.Status,
                appointment.StartsAt
            ),
            settings.PreIntakeEnabled,
            now
        );
        return view;
    }

    public async Task<PortalPreIntakeView> RevokePortalPreIntakeAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        int? version,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var stub = await PortalPreIntakeStubAsync(target, ownerId, appointmentId, ct);
        if (stub is null || stub.PatientAnonymized)
            throw new NotFoundException();
        await AvailabilityRepository.LockPatientAsync(db, target.ClinicId, stub.PatientId, ct);
        now = FreshNow(now);

        var appointment = await db.Appointments.SingleOrDefaultAsync(
            a =>
                a.ClinicId == target.ClinicId
                && a.OrganizationId == target.OrganizationId
                && a.Id == appointmentId
                && a.Origin == "Online",
            ct
        );
        if (appointment is null || appointment.PortalRequestOwnerId != ownerId)
            throw new NotFoundException();
        var patient = await db.Patients.SingleOrDefaultAsync(
            p => p.OrganizationId == target.OrganizationId && p.Id == appointment.PatientId,
            ct
        );
        if (patient is null || patient.IsAnonymized)
            throw new NotFoundException();

        var preIntake = await db.AppointmentPreIntakes.SingleOrDefaultAsync(
            x => x.ClinicId == target.ClinicId && x.AppointmentId == appointmentId,
            ct
        );
        if (preIntake is null || preIntake.Status != PreIntakeStatus.Submitted)
            throw new ConflictException("Não existe uma pré-ficha ativa para revogar.");
        if (version.HasValue && preIntake.Version != version.Value)
            throw new StaleVersionException();
        preIntake.Revoke(now);
        db.AuditEntries.Add(new(target.ClinicId, ownerId, "PreIntake.Revoked", preIntake.Id, now));
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new StaleVersionException();
        }
        return ToPortalView(
            preIntake,
            new PortalPreIntakeStub(
                appointment.PatientId,
                false,
                patient.Active,
                appointment.PendingApproval,
                appointment.Status,
                appointment.StartsAt
            ),
            await PreIntakeEnabledAsync(target.ClinicId, ct),
            now
        );
    }
}
