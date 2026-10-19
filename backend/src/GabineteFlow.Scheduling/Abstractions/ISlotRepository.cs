namespace GabineteFlow.Scheduling.Abstractions;

public sealed record AvailableSlot(Guid PractitionerId, DateTimeOffset StartsAt, DateTimeOffset EndsAt);

public sealed record SlotSearchResult(IReadOnlyList<AvailableSlot> Items, string TimeZone, bool Truncated);

public interface ISlotRepository
{
    Task<SlotSearchResult> SearchAsync(
        Guid clinic,
        Guid practitionerId,
        Guid serviceId,
        DateTimeOffset from,
        DateTimeOffset to,
        int stepMinutes,
        CancellationToken ct
    );
}
