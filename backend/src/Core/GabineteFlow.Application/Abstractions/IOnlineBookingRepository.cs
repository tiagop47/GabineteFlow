using GabineteFlow.Domain.Enums;

namespace GabineteFlow.Application.Abstractions;

/// <summary>
///     Composed online-booking persistence facade. New consumers should inject the narrow
///     segregated contract(s) from <c>SegregatedOnlineBookingRepositoryInterfaces.cs</c> (ISP).
/// </summary>
public interface IOnlineBookingRepository
    : IOnlineBookingConfigurationRepository,
        IOnlineBookingPublicCatalogRepository,
        IOnlineBookingRequestsRepository,
        IOnlineBookingPortalRepository;

public sealed record OnlineRequestSlotTarget(
    Guid ServiceId,
    Guid PractitionerId,
    Guid? EquipmentId,
    bool PendingApproval,
    AppointmentStatus Status,
    string Origin,
    bool HasPortalOwner,
    bool PatientActive,
    bool PatientAnonymized,
    DateTimeOffset? EffectiveExpiresAt
);
