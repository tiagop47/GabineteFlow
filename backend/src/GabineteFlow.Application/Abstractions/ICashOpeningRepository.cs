using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Application.Abstractions;

public interface ICashOpeningRepository
{
    Task<CashOpeningStatus> GetStatusAsync(
        Guid clinic,
        DateOnly today,
        TimeZoneInfo zone,
        CancellationToken ct
    );

    /// <summary>Takes the suggestion from the last close itself: the client never supplies it.</summary>
    Task OpenAsync(
        ClinicContext context,
        decimal amount,
        DateOnly today,
        TimeZoneInfo zone,
        DateTimeOffset at,
        CancellationToken ct
    );
}
