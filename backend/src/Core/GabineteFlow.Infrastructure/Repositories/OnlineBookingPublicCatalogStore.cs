using System.Data;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Persistence.Postgres;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Infrastructure.Repositories;

internal sealed class OnlineBookingPublicCatalogStore(ApplicationDbContext db)
{
    public async Task<PublicBookingTarget?> FindEnabledBySlugAsync(string slug, CancellationToken ct)
    {
        return await (
            from settings in db.OnlineBookingSettings.AsNoTracking()
            join owner in db.ClinicOrganizations.AsNoTracking() on settings.ClinicId equals owner.ClinicId
            where settings.Slug == slug && settings.Enabled
            select new PublicBookingTarget(settings.ClinicId, owner.OrganizationId)
        ).SingleOrDefaultAsync(ct);
    }

    public async Task<PublicBookingTarget?> FindPublicPageBySlugAsync(string slug, CancellationToken ct)
    {
        return await (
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
    }

    public async Task<byte[]?> GetCoverImageAsync(Guid clinic, string slug, CancellationToken ct)
    {
        return await (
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
    }

    public async Task<PublicBookingTarget?> FindPortalAccessBySlugAsync(string slug, CancellationToken ct)
    {
        return await (
            from settings in db.OnlineBookingSettings.AsNoTracking()
            join owner in db.ClinicOrganizations.AsNoTracking() on settings.ClinicId equals owner.ClinicId
            where settings.Slug == slug
            select new PublicBookingTarget(settings.ClinicId, owner.OrganizationId)
        ).SingleOrDefaultAsync(ct);
    }

    public async Task<PublicBookingTarget?> FindPublicAccessBySlugAsync(string slug, CancellationToken ct)
    {
        return await (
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
    }

    public Task<OnlineBookingSettings?> GetSettingsAsync(Guid clinic, CancellationToken ct)
    {
        return db.OnlineBookingSettings.SingleOrDefaultAsync(x => x.ClinicId == clinic, ct);
    }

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
        {
            return null;
        }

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
        return new PublicHomeContent(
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
    )
    {
        return await (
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
    }

    private async Task<IReadOnlyList<PublicNewsItem>> ListPublishedNewsAsync(
        Guid clinic,
        CancellationToken ct
    )
    {
        return await db
            .PublicNews.AsNoTracking()
            .Where(x =>
                x.ClinicId == clinic && x.Status == PublicNewsStatus.Published && x.PublishedAt != null
            )
            .OrderByDescending(x => x.PublishedAt)
            .ThenByDescending(x => x.Id)
            .Select(x => new PublicNewsItem(x.Id, x.Title, x.Body, x.PublishedAt!.Value))
            .ToListAsync(ct);
    }

    public async Task SaveSettingsAsync(
        OnlineBookingSettings settings,
        bool isNew,
        ClinicContext context,
        CancellationToken ct
    )
    {
        if (settings.ClinicId != context.ClinicId)
        {
            throw new NotFoundException();
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.AdvisoryLockAsync($"online-booking-settings:{context.ClinicId}", ct);
        var existingServiceIds = await db
            .OnlineBookingSettings.AsNoTracking()
            .Where(x => x.ClinicId == context.ClinicId)
            .Select(x => x.ServiceIds)
            .SingleOrDefaultAsync(ct);
        if (isNew && existingServiceIds is not null)
        {
            throw new StaleVersionException();
        }

        var added = settings.ServiceIds.Except(existingServiceIds ?? []).ToArray();
        if (added.Length > 0 && (await ListServicesAsync(context.ClinicId, added, ct)).Count != added.Length)
        {
            throw new DomainException(
                "Um dos serviços escolhidos não existe ou está inativo neste gabinete."
            );
        }

        if (settings.Enabled && (await ListBookablePractitionersAsync(context.ClinicId, ct)).Count == 0)
        {
            throw new DomainException(
                "Configure a disponibilidade de pelo menos um profissional antes de ativar a marcação online."
            );
        }

        if (isNew)
        {
            db.OnlineBookingSettings.Add(settings);
        }

        db.AuditEntries.Add(
            new AuditEntry(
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
            {
                throw new StaleVersionException();
            }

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
    )
    {
        return await PublishedServices(clinic, ids)
            .Select(x => new PublicService(x.Id, x.Name, x.DurationMinutes, x.EquipmentId))
            .ToListAsync(ct);
    }

    private async Task<IReadOnlyList<PublicHomeService>> ListHomeServicesAsync(
        Guid clinic,
        IReadOnlyList<Guid> ids,
        bool includePrices,
        CancellationToken ct
    )
    {
        return await PublishedServices(clinic, ids)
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
    }

    // One definition for the booking page and the homepage: chosen for online booking, active, this clinic.
    private IQueryable<Service> PublishedServices(Guid clinic, IReadOnlyList<Guid> ids)
    {
        return db
            .Services.AsNoTracking()
            .Where(x => x.ClinicId == clinic && x.Active && ids.Contains(x.Id))
            .OrderBy(x => x.Name);
    }

    private async Task<IReadOnlyList<HomeEquipment>> ListHomeEquipmentAsync(Guid clinic, CancellationToken ct)
    {
        return await db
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
    }

    public Task<PublicProfile?> GetProfileAsync(Guid clinic, CancellationToken ct)
    {
        return db.PublicProfiles.SingleOrDefaultAsync(x => x.ClinicId == clinic, ct);
    }

    public Task<bool> HasCoverPhotoAsync(Guid clinic, CancellationToken ct)
    {
        return db
            .OnlineBookingCoverPhotos.AsNoTracking()
            .AnyAsync(p => p.ClinicId == clinic && p.Png != null, ct);
    }

    public async Task SaveProfileAsync(
        PublicProfile profile,
        bool isNew,
        ClinicContext context,
        CancellationToken ct
    )
    {
        if (profile.ClinicId != context.ClinicId)
        {
            throw new NotFoundException();
        }

        if (isNew)
        {
            db.PublicProfiles.Add(profile);
        }

        // Technical identifiers only: the profile text never goes to the audit trail.
        db.AuditEntries.Add(
            new AuditEntry(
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

    // One definition for the booking page and the point photo checks: active team practitioner
    // with enforced non-empty availability and no inactive linked staff member.
    private IQueryable<Practitioner> BookablePractitioners(Guid clinic) =>
        TeamPractitioners
            .Active(db, clinic)
            .AsNoTracking()
            .Where(practitioner =>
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
            );

    private IQueryable<Equipment> PublishedEquipment(Guid clinic) =>
        db.Equipment.AsNoTracking().Where(x => x.ClinicId == clinic && x.Active && x.Published);

    private IQueryable<OnlineBookingPhoto> PublishedPhotos(Guid clinic) =>
        db.Set<OnlineBookingPhoto>()
            .Where(photo => photo.ClinicId == clinic && photo.Published && photo.Png != null);

    public async Task<IReadOnlyList<PublicPractitioner>> ListBookablePractitionersAsync(
        Guid clinic,
        CancellationToken ct
    )
    {
        return await (
            from practitioner in BookablePractitioners(clinic)
            orderby practitioner.Name, practitioner.Id
            select new PublicPractitioner(
                practitioner.Id,
                practitioner.Name,
                PublishedPhotos(clinic).Any(photo => photo.PractitionerId == practitioner.Id)
                    ? "/api/public/booking/"
                        + db.OnlineBookingSettings.Where(s => s.ClinicId == clinic)
                            .Select(s => s.Slug)
                            .FirstOrDefault()
                        + "/images/"
                        + practitioner.Id.ToString()
                    : null
            )
        ).ToListAsync(ct);
    }

    public Task<bool> IsPublicPractitionerPhotoVisibleAsync(
        Guid clinic,
        Guid practitionerId,
        CancellationToken ct
    ) =>
        BookablePractitioners(clinic)
            .Where(practitioner => practitioner.Id == practitionerId)
            .Select(practitioner =>
                PublishedPhotos(clinic).Any(photo => photo.PractitionerId == practitioner.Id)
            )
            .SingleOrDefaultAsync(ct);

    public async Task<IReadOnlySet<Guid>> ListPublishedPhotoSubjectIdsAsync(
        Guid clinic,
        IReadOnlyCollection<Guid> subjectIds,
        CancellationToken ct
    )
    {
        if (subjectIds.Count == 0)
        {
            return new HashSet<Guid>();
        }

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
    )
    {
        return await PublishedEquipment(clinic)
            .OrderBy(x => x.Name)
            .ThenBy(x => x.Id)
            .Select(x => new PublicPractitioner(
                x.Id,
                x.Name,
                PublishedPhotos(clinic).Any(photo => photo.PractitionerId == x.Id)
                    ? "/api/public/booking/"
                        + db.OnlineBookingSettings.Where(s => s.ClinicId == clinic)
                            .Select(s => s.Slug)
                            .FirstOrDefault()
                        + "/images/"
                        + x.Id.ToString()
                    : null
            ))
            .ToListAsync(ct);
    }

    public Task<bool> IsPublicEquipmentPhotoVisibleAsync(
        Guid clinic,
        Guid equipmentId,
        CancellationToken ct
    ) =>
        PublishedEquipment(clinic)
            .Where(x => x.Id == equipmentId)
            .Select(x => PublishedPhotos(clinic).Any(photo => photo.PractitionerId == x.Id))
            .SingleOrDefaultAsync(ct);

    public Task<byte[]?> GetVisiblePublicPhotoAsync(Guid clinic, Guid subjectId, CancellationToken ct) =>
        PublishedPhotos(clinic)
            .Where(photo =>
                photo.PractitionerId == subjectId
                && (
                    BookablePractitioners(clinic).Any(practitioner => practitioner.Id == subjectId)
                    || PublishedEquipment(clinic).Any(equipment => equipment.Id == subjectId)
                )
            )
            .Select(photo => photo.Png)
            .SingleOrDefaultAsync(ct);

    public async Task<IReadOnlyList<PublicEquipmentAvailability>> ListPublishedEquipmentStateAsync(
        Guid clinic,
        CancellationToken ct
    )
    {
        return await db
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
    }

    private sealed record HomeEquipment(PublicHomeEquipment Equipment, bool HasPhoto);
}
