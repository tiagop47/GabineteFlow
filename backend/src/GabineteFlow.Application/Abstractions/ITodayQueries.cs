using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Application.Abstractions;

public interface ITodayQueries
{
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
