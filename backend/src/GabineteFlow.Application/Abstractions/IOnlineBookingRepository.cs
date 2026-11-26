using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;

namespace GabineteFlow.Application.Abstractions;

public interface IOnlineBookingRepository
{
    /// <summary>Public address lookup for booking endpoints (requires bookings enabled).</summary>
    Task<PublicBookingTarget?> FindEnabledBySlugAsync(string slug, CancellationToken ct);

    /// <summary>Public address lookup for the homepage (PagePublished ?? Enabled).</summary>
    Task<PublicBookingTarget?> FindPublicPageBySlugAsync(string slug, CancellationToken ct);

    /// <summary>Cover PNG of the public homepage, revalidating the address and its publication rule
    /// (PagePublished ?? Enabled) in the same query; null when absent or hidden.</summary>
    Task<byte[]?> GetCoverImageAsync(Guid clinic, string slug, CancellationToken ct);

    /// <summary>Public address lookup for shared public resources and portal reads (Enabled || PagePublished == true).</summary>
    Task<PublicBookingTarget?> FindPublicAccessBySlugAsync(string slug, CancellationToken ct);

    /// <summary>Portal address lookup needing only settings and license, so pre-intake stays reachable while
    /// booking is paused.</summary>
    Task<PublicBookingTarget?> FindPortalAccessBySlugAsync(string slug, CancellationToken ct);

    Task<OnlineBookingSettings?> GetSettingsAsync(Guid clinic, CancellationToken ct);

    /// <summary>Reads the enabled homepage and its publication data from a single snapshot of this address.</summary>
    Task<PublicHomeContent?> GetEnabledHomeAsync(Guid clinic, string slug, CancellationToken ct);

    /// <summary>Published public pages (PagePublished ?? Enabled) of the given establishments of one
    /// organization, with only the fields the public pages already expose.</summary>
    Task<IReadOnlyList<PublicStoreRow>> ListPublishedStoresAsync(
        Guid organizationId,
        IReadOnlyCollection<Guid> clinicIds,
        CancellationToken ct
    );

    /// <summary>Saves new or changed settings; a slug already used by another clinic is a conflict.</summary>
    Task SaveSettingsAsync(
        OnlineBookingSettings settings,
        bool isNew,
        ClinicContext context,
        CancellationToken ct
    );

    Task<(string Name, string TimeZone)> GetClinicAsync(Guid clinic, CancellationToken ct);

    Task<IReadOnlyList<PublicService>> ListServicesAsync(
        Guid clinic,
        IReadOnlyList<Guid> ids,
        CancellationToken ct
    );

    Task<PublicProfile?> GetProfileAsync(Guid clinic, CancellationToken ct);

    /// <summary>True when the clinic has a non-empty cover photo stored, without loading the PNG bytes.</summary>
    Task<bool> HasCoverPhotoAsync(Guid clinic, CancellationToken ct);

    /// <summary>Saves the homepage content; a concurrent first save or a stale version is a stale-version error.</summary>
    Task SaveProfileAsync(PublicProfile profile, bool isNew, ClinicContext context, CancellationToken ct);

    /// <summary>Active practitioners with a configured working schedule; others are never offered online.</summary>
    Task<IReadOnlyList<PublicPractitioner>> ListBookablePractitionersAsync(Guid clinic, CancellationToken ct);

    /// <summary>Subject IDs (practitioners or equipment) of this clinic that currently have a published non-empty photo.</summary>
    Task<IReadOnlySet<Guid>> ListPublishedPhotoSubjectIdsAsync(
        Guid clinic,
        IReadOnlyCollection<Guid> subjectIds,
        CancellationToken ct
    );

    /// <summary>Published, active machines of the clinic, with their public photo when published.</summary>
    Task<IReadOnlyList<PublicPractitioner>> ListPublishedEquipmentForBookingAsync(
        Guid clinic,
        CancellationToken ct
    );

    /// <summary>Published, active machines with maintenance state and public photo; slots are left empty.</summary>
    Task<IReadOnlyList<PublicEquipmentAvailability>> ListPublishedEquipmentStateAsync(
        Guid clinic,
        CancellationToken ct
    );

    /// <summary>Replays an existing receipt, prepares read-only checks outside the clinic lock, then serializes
    /// the pending limits, unverified patient creation and receipt persistence under the clinic lock.</summary>
    Task<OnlineBookingReceipt> ExecuteRequestAsync<TPrepared>(
        Guid clinic,
        string key,
        string hash,
        DateTimeOffset now,
        Func<Task<TPrepared>> prepare,
        Func<TPrepared, Task<OnlineBookingReceipt>> commit,
        CancellationToken ct
    );

    /// <summary>Creates a separate unverified patient; never associates a public request by name/phone alone.</summary>
    Task<Guid> CreateUnverifiedPatientAsync(
        Guid clinic,
        string name,
        string phone,
        string? email,
        DateTimeOffset now,
        CancellationToken ct
    );

    /// <summary>Deactivates a patient created by a request that could not be booked (no physical delete).</summary>
    Task DeactivatePatientAsync(Guid patient, CancellationToken ct);

    Task<IReadOnlyList<PendingOnlineRequest>> ListPendingAsync(
        Guid clinic,
        DateTimeOffset now,
        CancellationToken ct
    );

    Task<int> CountPendingByPhoneAsync(Guid clinic, string phone, DateTimeOffset now, CancellationToken ct);

    Task<PortalBookingRequests> ListPortalRequestsAsync(
        PublicBookingTarget target,
        string ownerId,
        int page,
        DateTimeOffset now,
        CancellationToken ct
    );

    /// <summary>Usable session packs of the patients bound to this portal owner in the exact clinic and
    /// organization. Ownership comes from PortalRequestOwnerId plus the verified account email (already
    /// normalized to lowercase); contact data never links accounts.</summary>
    Task<IReadOnlyList<PortalSessionPackView>> ListPortalPacksAsync(
        PublicBookingTarget target,
        string ownerId,
        string verifiedEmail,
        DateTimeOffset now,
        CancellationToken ct
    );

    /// <summary>Name and phone of the caller's own still-unverified online request, in this exact clinic
    /// and organization. Never associates by contact and excludes inactive or anonymized patients.</summary>
    Task<PortalOwnContact?> GetPortalOwnContactAsync(
        PublicBookingTarget target,
        string ownerId,
        CancellationToken ct
    );

    Task<OnlineRequestSlotTarget?> GetProposalSlotTargetAsync(
        Guid clinic,
        Guid appointmentId,
        CancellationToken ct
    );

    Task<PendingOnlineRequest> ProposeAsync(
        ClinicContext context,
        Guid appointmentId,
        int version,
        DateTimeOffset proposedStart,
        DateTimeOffset now,
        CancellationToken ct
    );

    Task<PortalBookingRequest> AcceptProposalAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        int proposalVersion,
        DateTimeOffset now,
        Func<CancellationToken, Task<bool>> isLicensed,
        CancellationToken ct
    );

    Task<PortalBookingRequest> DeclineProposalAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        int proposalVersion,
        DateTimeOffset now,
        Func<CancellationToken, Task<bool>> isLicensed,
        CancellationToken ct
    );

    /// <summary>Reads the caller's own pre-intake; null when none exists (the appointment must still be theirs).</summary>
    Task<PortalPreIntakeView?> GetPortalPreIntakeAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        DateTimeOffset now,
        CancellationToken ct
    );

    /// <summary>Creates or edits the caller's own pre-intake under the patient lock; stale versions are 412,
    /// unique races 409, ineligible states 409.</summary>
    Task<PortalPreIntakeView> SavePortalPreIntakeAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        SavePortalPreIntakeRequest request,
        DateTimeOffset now,
        CancellationToken ct
    );

    /// <summary>Withdraws consent (art. 7(3)) even when booking is paused or the appointment is closed; a null
    /// version skips the concurrency check (revoke stays exercisable without a body).</summary>
    Task<PortalPreIntakeView> RevokePortalPreIntakeAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        int? version,
        DateTimeOffset now,
        CancellationToken ct
    );
}

public sealed record OnlineRequestSlotTarget(
    Guid ServiceId,
    Guid PractitionerId,
    Guid? EquipmentId,
    bool PendingApproval,
    GabineteFlow.Domain.Enums.AppointmentStatus Status,
    string Origin,
    bool HasPortalOwner,
    bool PatientActive,
    bool PatientAnonymized,
    DateTimeOffset? EffectiveExpiresAt
);
