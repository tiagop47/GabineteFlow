using System.Data;
using System.Text.Json;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed class OnlineBookingRepository(ApplicationDbContext db) : IOnlineBookingRepository
{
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
                && x.OnlineRequestExpiresAt <= now
            )
            .Select(x => new { x.Id, x.ClinicId })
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
                        .SetProperty(x => x.Version, x => x.Version + 1),
                ct
            );
        db.AuditEntries.AddRange(
            expired.Select(x => new AuditEntry(
                x.ClinicId,
                "online-booking-expiry",
                "Appointment.OnlineExpired",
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

    public async Task<PublicBookingTarget?> FindPublicAccessBySlugAsync(string slug, CancellationToken ct) =>
        await (
            from settings in db.OnlineBookingSettings.AsNoTracking()
            join owner in db.ClinicOrganizations.AsNoTracking() on settings.ClinicId equals owner.ClinicId
            join profile in db.PublicProfiles.AsNoTracking()
                on settings.ClinicId equals profile.ClinicId
                into profiles
            from profile in profiles.DefaultIfEmpty()
            where
                settings.Slug == slug
                && (settings.Enabled || (profile != null && profile.PagePublished == true))
            select new PublicBookingTarget(settings.ClinicId, owner.OrganizationId)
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
        var services = await ListHomeServicesAsync(clinic, home.ServiceIds, ct);
        var team = await ListBookablePractitionersAsync(clinic, ct);
        var equipment =
            home.Profile?.ShowEquipment == true ? await ListPublishedEquipmentAsync(clinic, ct) : [];
        var news = await ListPublishedNewsAsync(clinic, ct);
        await snapshot.CommitAsync(ct);
        return new(
            home.Name,
            home.TimeZone,
            home.Intro,
            home.Profile,
            services,
            team,
            equipment,
            home.Enabled,
            news
        );
    }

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
                    .FirstOrDefault()
            ))
            .ToListAsync(ct);

    // One definition for the booking page and the homepage: chosen for online booking, active, this clinic.
    private IQueryable<Service> PublishedServices(Guid clinic, IReadOnlyList<Guid> ids) =>
        db
            .Services.AsNoTracking()
            .Where(x => x.ClinicId == clinic && x.Active && ids.Contains(x.Id))
            .OrderBy(x => x.Name);

    private async Task<IReadOnlyList<PublicHomeEquipment>> ListPublishedEquipmentAsync(
        Guid clinic,
        CancellationToken ct
    ) =>
        await db
            .Equipment.AsNoTracking()
            .Where(x => x.ClinicId == clinic && x.Active && x.Published)
            .OrderBy(x => x.Name)
            .ThenBy(x => x.Id)
            .Select(x => new PublicHomeEquipment(x.Id, x.Name, x.PublicDescription))
            .ToListAsync(ct);

    public Task<PublicProfile?> GetProfileAsync(Guid clinic, CancellationToken ct) =>
        db.PublicProfiles.SingleOrDefaultAsync(x => x.ClinicId == clinic, ct);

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
        var items = await db
            .Appointments.AsNoTracking()
            .Where(appointment =>
                appointment.ClinicId == target.ClinicId
                && appointment.OrganizationId == target.OrganizationId
                && appointment.Origin == "Online"
                && appointment.PortalRequestOwnerId == ownerId
                && !appointment.Patient.IsAnonymized
            )
            .OrderByDescending(appointment => appointment.StartsAt)
            .ThenByDescending(appointment => appointment.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize + 1)
            .Select(appointment => new PortalBookingRequest(
                appointment.Id,
                appointment.StartsAt,
                appointment.ServiceName,
                appointment.Practitioner.Name,
                appointment.PendingApproval
                    ? appointment.OnlineRequestExpiresAt > now
                        ? PortalBookingStatus.Pending
                        : PortalBookingStatus.Cancelled
                    : appointment.Status == AppointmentStatus.Cancelled
                        ? PortalBookingStatus.Cancelled
                        : appointment.Status == AppointmentStatus.Completed
                            ? PortalBookingStatus.Completed
                            : appointment.Status == AppointmentStatus.NoShow
                                ? PortalBookingStatus.NoShow
                                : PortalBookingStatus.Accepted
            ))
            .ToListAsync(ct);

        return new(timeZone, items.Take(pageSize).ToArray(), items.Count > pageSize);
    }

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
                && appointment.OnlineRequestExpiresAt > now
                && appointment.Status == AppointmentStatus.Scheduled
                && appointment.EndsAt > now
                && appointment.StartsAt > now.AddMinutes(-GabineteFlow.Domain.Rules.MaxDurationMinutes)
            orderby appointment.StartsAt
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
                practitioner.Name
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
                && appointment.OnlineRequestExpiresAt > now
                && appointment.Status == AppointmentStatus.Scheduled
                && appointment.EndsAt > now
                && patient.Phone != null
                && forms.Contains(patient.Phone)
                && appointment.StartsAt > now.AddMinutes(-GabineteFlow.Domain.Rules.MaxDurationMinutes)
            select appointment.Id
        ).CountAsync(ct);
    }
}
