using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Application.Abstractions;

public interface ITodayQueries
{
    Task<int> CountPendingOnlineRequestsAsync(Guid clinicId, CancellationToken ct);

    Task<int> CountXdContactIssuesAsync(Guid clinicId, CancellationToken ct);

    Task<TodayExpiringPacks> GetExpiringPacksAsync(
        Guid clinicId,
        DateTimeOffset nowUtc,
        DateTimeOffset windowEndUtc,
        CancellationToken ct
    );

    Task<IReadOnlyDictionary<Guid, TodayPreIntakeFlags>> GetPreIntakeFlagsAsync(
        Guid clinicId,
        IReadOnlyCollection<Guid> appointmentIds,
        DateTimeOffset nowUtc,
        bool onlineBookingLicensed,
        CancellationToken ct
    );
}
