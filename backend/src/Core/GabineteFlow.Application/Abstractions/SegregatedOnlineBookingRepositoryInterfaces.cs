using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;

namespace GabineteFlow.Application.Abstractions;

/// <summary>Segregated ISP contract for clinic online-booking settings, public profile, and readiness checks.</summary>
public interface IOnlineBookingConfigurationRepository
{
    Task<OnlineBookingSettings?> GetSettingsAsync(Guid clinic, CancellationToken ct);

    Task SaveSettingsAsync(
        OnlineBookingSettings settings,
        bool isNew,
        ClinicContext context,
        CancellationToken ct
    );

    Task<PublicProfile?> GetProfileAsync(Guid clinic, CancellationToken ct);
    Task<bool> HasCoverPhotoAsync(Guid clinic, CancellationToken ct);
    Task SaveProfileAsync(PublicProfile profile, bool isNew, ClinicContext context, CancellationToken ct);
    Task<IReadOnlyList<PublicPractitioner>> ListBookablePractitionersAsync(Guid clinic, CancellationToken ct);

    Task<IReadOnlySet<Guid>> ListPublishedPhotoSubjectIdsAsync(
        Guid clinic,
        IReadOnlyCollection<Guid> subjectIds,
        CancellationToken ct
    );

    Task<IReadOnlyList<PublicService>> ListServicesAsync(
        Guid clinic,
        IReadOnlyList<Guid> ids,
        CancellationToken ct
    );
}

/// <summary>Segregated ISP contract for public-facing booking catalog, slug lookups, and submission persistence.</summary>
public interface IOnlineBookingPublicCatalogRepository
{
    Task<PublicBookingTarget?> FindEnabledBySlugAsync(string slug, CancellationToken ct);
    Task<PublicBookingTarget?> FindPublicPageBySlugAsync(string slug, CancellationToken ct);
    Task<byte[]?> GetCoverImageAsync(Guid clinic, string slug, CancellationToken ct);
    Task<PublicBookingTarget?> FindPublicAccessBySlugAsync(string slug, CancellationToken ct);
    Task<PublicBookingTarget?> FindPortalAccessBySlugAsync(string slug, CancellationToken ct);
    Task<PublicHomeContent?> GetEnabledHomeAsync(Guid clinic, string slug, CancellationToken ct);

    Task<IReadOnlyList<PublicStoreRow>> ListPublishedStoresAsync(
        Guid organizationId,
        IReadOnlyCollection<Guid> clinicIds,
        CancellationToken ct
    );

    Task<(string Name, string TimeZone)> GetClinicAsync(Guid clinic, CancellationToken ct);

    Task<IReadOnlyList<PublicPractitioner>> ListPublishedEquipmentForBookingAsync(
        Guid clinic,
        CancellationToken ct
    );
    Task<bool> IsPublicPractitionerPhotoVisibleAsync(Guid clinic, Guid practitionerId, CancellationToken ct);
    Task<bool> IsPublicEquipmentPhotoVisibleAsync(Guid clinic, Guid equipmentId, CancellationToken ct);
    Task<byte[]?> GetVisiblePublicPhotoAsync(Guid clinic, Guid subjectId, CancellationToken ct);
    Task<IReadOnlyList<PublicEquipmentAvailability>> ListPublishedEquipmentStateAsync(
        Guid clinic,
        CancellationToken ct
    );

    Task<OnlineBookingReceipt> ExecuteRequestAsync<TPrepared>(
        Guid clinic,
        string key,
        string hash,
        DateTimeOffset now,
        Func<Task<TPrepared>> prepare,
        Func<TPrepared, Task<OnlineBookingReceipt>> commit,
        CancellationToken ct
    );

    Task<Guid> CreateUnverifiedPatientAsync(
        Guid clinic,
        string name,
        string phone,
        string? email,
        DateTimeOffset now,
        CancellationToken ct
    );

    Task DeactivatePatientAsync(Guid patient, CancellationToken ct);
    Task<int> CountPendingByPhoneAsync(Guid clinic, string phone, DateTimeOffset now, CancellationToken ct);
}

/// <summary>Segregated ISP contract for reception pending-request queues and counter-proposals.</summary>
public interface IOnlineBookingRequestsRepository
{
    Task<IReadOnlyList<PendingOnlineRequest>> ListPendingAsync(
        Guid clinic,
        DateTimeOffset now,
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
}

/// <summary>Segregated ISP contract for authenticated patient-portal requests, packs, proposals, and pre-intake.</summary>
public interface IOnlineBookingPortalRepository
{
    Task<PortalBookingRequests> ListPortalRequestsAsync(
        PublicBookingTarget target,
        string ownerId,
        int page,
        DateTimeOffset now,
        CancellationToken ct
    );

    Task<IReadOnlyList<PortalSessionPackView>> ListPortalPacksAsync(
        PublicBookingTarget target,
        string ownerId,
        string verifiedEmail,
        DateTimeOffset now,
        CancellationToken ct
    );

    Task<PortalOwnContact?> GetPortalOwnContactAsync(
        PublicBookingTarget target,
        string ownerId,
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

    Task<PortalPreIntakeView?> GetPortalPreIntakeAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        DateTimeOffset now,
        CancellationToken ct
    );

    Task<PortalPreIntakeView> SavePortalPreIntakeAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        SavePortalPreIntakeRequest request,
        DateTimeOffset now,
        CancellationToken ct
    );

    Task<PortalPreIntakeView> RevokePortalPreIntakeAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        int? version,
        DateTimeOffset now,
        CancellationToken ct
    );
}
