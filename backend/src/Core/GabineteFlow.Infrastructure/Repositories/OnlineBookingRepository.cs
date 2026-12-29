using System.Text.Json;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure.Integrations;
using GabineteFlow.Persistence.Postgres;
using GabineteFlow.Scheduling.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Repositories;

/// <summary>
///     Composes the five focused online-booking persistence stores (public catalog, pending requests,
///     patient portal, pre-intake, and counter-proposals) behind <see cref="IOnlineBookingRepository" />.
/// </summary>
public sealed class OnlineBookingRepository : IOnlineBookingRepository
{
    private readonly OnlineBookingPublicCatalogStore catalog;
    private readonly ApplicationDbContext db;
    private readonly OnlineBookingPendingRequestsStore pending;
    private readonly OnlineBookingPortalStore portal;
    private readonly OnlineBookingPreIntakeStore preIntake;
    private readonly OnlineBookingProposalsStore proposals;

    public OnlineBookingRepository(
        ApplicationDbContext db,
        ISlotRepository? slots = null,
        TimeProvider? clock = null
    )
    {
        this.db = db;
        catalog = new OnlineBookingPublicCatalogStore(db);
        pending = new OnlineBookingPendingRequestsStore(db);
        portal = new OnlineBookingPortalStore(db, catalog, clock);
        preIntake = new OnlineBookingPreIntakeStore(db, clock);
        proposals = new OnlineBookingProposalsStore(db, slots, clock, pending, portal);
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
        {
            return existing;
        }

        // Heavy read-only validation and slot search run outside the clinic-wide lock.
        var prepared = await prepare();
        db.ChangeTracker.Clear();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Serializes the per-clinic pending limit, per-phone limit and patient creation across API instances.
        await db.Database.AdvisoryLockAsync($"public-booking:{clinic}", ct);
        var replay = await ReplaySubmissionAsync(clinic, key, hash, ct);
        if (replay is not null)
        {
            return replay;
        }

        // After the idempotency lock, before any practitioner lock: a time-zone change cannot race the request.
        await AvailabilityRepository.LockClinicAsync(db, clinic, ct);
        await RequireActiveEstablishmentAsync(db, clinic, ct);
        if (await db.Appointments.CountAsync(x => x.ClinicId == clinic && x.PendingApproval, ct) >= 200)
        {
            // Sweep only a bounded mini-batch when the cap is reached instead of scanning on every submission.
            await ExpireAsync(db, clinic, now, ct, 200);
            if (await db.Appointments.CountAsync(x => x.ClinicId == clinic && x.PendingApproval, ct) >= 200)
            {
                throw new ConflictException(
                    "O gabinete tem muitos pedidos em análise. Contacte-o diretamente."
                );
            }
        }

        var receipt = await commit(prepared);
        db.PublicBookingSubmissions.Add(
            new PublicBookingSubmission(clinic, key, hash, JsonSerializer.Serialize(receipt), now)
        );
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return receipt;
    }

    // Public catalog & settings
    public Task<PublicBookingTarget?> FindEnabledBySlugAsync(string slug, CancellationToken ct)
    {
        return catalog.FindEnabledBySlugAsync(slug, ct);
    }

    public Task<PublicBookingTarget?> FindPublicPageBySlugAsync(string slug, CancellationToken ct)
    {
        return catalog.FindPublicPageBySlugAsync(slug, ct);
    }

    public Task<byte[]?> GetCoverImageAsync(Guid clinic, string slug, CancellationToken ct)
    {
        return catalog.GetCoverImageAsync(clinic, slug, ct);
    }

    public Task<PublicBookingTarget?> FindPublicAccessBySlugAsync(string slug, CancellationToken ct)
    {
        return catalog.FindPublicAccessBySlugAsync(slug, ct);
    }

    public Task<PublicBookingTarget?> FindPortalAccessBySlugAsync(string slug, CancellationToken ct)
    {
        return catalog.FindPortalAccessBySlugAsync(slug, ct);
    }

    public Task<OnlineBookingSettings?> GetSettingsAsync(Guid clinic, CancellationToken ct)
    {
        return catalog.GetSettingsAsync(clinic, ct);
    }

    public Task<PublicHomeContent?> GetEnabledHomeAsync(Guid clinic, string slug, CancellationToken ct)
    {
        return catalog.GetEnabledHomeAsync(clinic, slug, ct);
    }

    public Task<IReadOnlyList<PublicStoreRow>> ListPublishedStoresAsync(
        Guid organizationId,
        IReadOnlyCollection<Guid> clinicIds,
        CancellationToken ct
    )
    {
        return catalog.ListPublishedStoresAsync(organizationId, clinicIds, ct);
    }

    public Task SaveSettingsAsync(
        OnlineBookingSettings settings,
        bool isNew,
        ClinicContext context,
        CancellationToken ct
    )
    {
        return catalog.SaveSettingsAsync(settings, isNew, context, ct);
    }

    public Task<(string Name, string TimeZone)> GetClinicAsync(Guid clinic, CancellationToken ct)
    {
        return catalog.GetClinicAsync(clinic, ct);
    }

    public Task<IReadOnlyList<PublicService>> ListServicesAsync(
        Guid clinic,
        IReadOnlyList<Guid> ids,
        CancellationToken ct
    )
    {
        return catalog.ListServicesAsync(clinic, ids, ct);
    }

    public Task<PublicProfile?> GetProfileAsync(Guid clinic, CancellationToken ct)
    {
        return catalog.GetProfileAsync(clinic, ct);
    }

    public Task<bool> HasCoverPhotoAsync(Guid clinic, CancellationToken ct)
    {
        return catalog.HasCoverPhotoAsync(clinic, ct);
    }

    public Task SaveProfileAsync(
        PublicProfile profile,
        bool isNew,
        ClinicContext context,
        CancellationToken ct
    )
    {
        return catalog.SaveProfileAsync(profile, isNew, context, ct);
    }

    public Task<IReadOnlyList<PublicPractitioner>> ListBookablePractitionersAsync(
        Guid clinic,
        CancellationToken ct
    )
    {
        return catalog.ListBookablePractitionersAsync(clinic, ct);
    }

    public Task<IReadOnlySet<Guid>> ListPublishedPhotoSubjectIdsAsync(
        Guid clinic,
        IReadOnlyCollection<Guid> subjectIds,
        CancellationToken ct
    )
    {
        return catalog.ListPublishedPhotoSubjectIdsAsync(clinic, subjectIds, ct);
    }

    public Task<IReadOnlyList<PublicPractitioner>> ListPublishedEquipmentForBookingAsync(
        Guid clinic,
        CancellationToken ct
    )
    {
        return catalog.ListPublishedEquipmentForBookingAsync(clinic, ct);
    }

    public Task<bool> IsPublicPractitionerPhotoVisibleAsync(
        Guid clinic,
        Guid practitionerId,
        CancellationToken ct
    )
    {
        return catalog.IsPublicPractitionerPhotoVisibleAsync(clinic, practitionerId, ct);
    }

    public Task<bool> IsPublicEquipmentPhotoVisibleAsync(Guid clinic, Guid equipmentId, CancellationToken ct)
    {
        return catalog.IsPublicEquipmentPhotoVisibleAsync(clinic, equipmentId, ct);
    }

    public Task<IReadOnlyList<PublicEquipmentAvailability>> ListPublishedEquipmentStateAsync(
        Guid clinic,
        CancellationToken ct
    )
    {
        return catalog.ListPublishedEquipmentStateAsync(clinic, ct);
    }

    // Pending requests
    public Task<IReadOnlyList<PendingOnlineRequest>> ListPendingAsync(
        Guid clinic,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        return pending.ListPendingAsync(clinic, now, ct);
    }

    public Task<int> CountPendingByPhoneAsync(
        Guid clinic,
        string phone,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        return pending.CountPendingByPhoneAsync(clinic, phone, now, ct);
    }

    // Patient portal
    public Task<Guid> CreateUnverifiedPatientAsync(
        Guid clinic,
        string name,
        string phone,
        string? email,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        return portal.CreateUnverifiedPatientAsync(clinic, name, phone, email, now, ct);
    }

    public Task DeactivatePatientAsync(Guid patient, CancellationToken ct)
    {
        return portal.DeactivatePatientAsync(patient, ct);
    }

    public Task<PortalBookingRequests> ListPortalRequestsAsync(
        PublicBookingTarget target,
        string ownerId,
        int page,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        return portal.ListPortalRequestsAsync(target, ownerId, page, now, ct);
    }

    public Task<IReadOnlyList<PortalSessionPackView>> ListPortalPacksAsync(
        PublicBookingTarget target,
        string ownerId,
        string verifiedEmail,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        return portal.ListPortalPacksAsync(target, ownerId, verifiedEmail, now, ct);
    }

    public Task<PortalOwnContact?> GetPortalOwnContactAsync(
        PublicBookingTarget target,
        string ownerId,
        CancellationToken ct
    )
    {
        return portal.GetPortalOwnContactAsync(target, ownerId, ct);
    }

    // Pre-intake
    public Task<PortalPreIntakeView?> GetPortalPreIntakeAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        return preIntake.GetPortalPreIntakeAsync(target, ownerId, appointmentId, now, ct);
    }

    public Task<PortalPreIntakeView> SavePortalPreIntakeAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        SavePortalPreIntakeRequest request,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        return preIntake.SavePortalPreIntakeAsync(target, ownerId, appointmentId, request, now, ct);
    }

    public Task<PortalPreIntakeView> RevokePortalPreIntakeAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        int? version,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        return preIntake.RevokePortalPreIntakeAsync(target, ownerId, appointmentId, version, now, ct);
    }

    // Counter-proposals
    public Task<OnlineRequestSlotTarget?> GetProposalSlotTargetAsync(
        Guid clinic,
        Guid appointmentId,
        CancellationToken ct
    )
    {
        return proposals.GetProposalSlotTargetAsync(clinic, appointmentId, ct);
    }

    public Task<PendingOnlineRequest> ProposeAsync(
        ClinicContext context,
        Guid appointmentId,
        int version,
        DateTimeOffset proposedStart,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        return proposals.ProposeAsync(context, appointmentId, version, proposedStart, now, ct);
    }

    public Task<PortalBookingRequest> AcceptProposalAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        int proposalVersion,
        DateTimeOffset now,
        Func<CancellationToken, Task<bool>> isLicensed,
        CancellationToken ct
    )
    {
        return proposals.AcceptProposalAsync(
            target,
            ownerId,
            appointmentId,
            proposalVersion,
            now,
            isLicensed,
            ct
        );
    }

    public Task<PortalBookingRequest> DeclineProposalAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        int proposalVersion,
        DateTimeOffset now,
        Func<CancellationToken, Task<bool>> isLicensed,
        CancellationToken ct
    )
    {
        return proposals.DeclineProposalAsync(
            target,
            ownerId,
            appointmentId,
            proposalVersion,
            now,
            isLicensed,
            ct
        );
    }

    internal static DateTimeOffset FreshNow(TimeProvider? clock, DateTimeOffset initial)
    {
        if (clock is null)
        {
            return initial;
        }

        var current = clock.GetUtcNow();
        return current > initial ? current : initial;
    }

    internal static Task RequireActiveEstablishmentAsync(
        ApplicationDbContext db,
        Guid clinic,
        CancellationToken ct
    )
    {
        return AdminEstablishmentStatusReader.RequireActiveAsync(db, clinic, ct);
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
        {
            return null;
        }

        if (replay.RequestHash != hash)
        {
            throw new ConflictException("Idempotency-Key já usada com dados diferentes.");
        }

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
        {
            return 0;
        }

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
        {
            await transaction.CommitAsync(ct);
        }

        return cancelled;
    }
}
