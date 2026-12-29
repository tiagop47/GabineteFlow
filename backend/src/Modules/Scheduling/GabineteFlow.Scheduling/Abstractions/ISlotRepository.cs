using GabineteFlow.Domain.Entities;

namespace GabineteFlow.Scheduling.Abstractions;

public sealed record AvailableSlot(Guid PractitionerId, DateTimeOffset StartsAt, DateTimeOffset EndsAt);

public sealed record SlotSearchResult(IReadOnlyList<AvailableSlot> Items, string TimeZone, bool Truncated);

public interface ISlotRepository
{
    // Services without an available slot are omitted. Ties use the lowest practitioner ID.
    Task<IReadOnlyDictionary<Guid, AvailableSlot>> FirstByServiceAsync(
        Guid clinic,
        IReadOnlyList<Guid> practitionerIds,
        IReadOnlyList<Guid> serviceIds,
        DateTimeOffset from,
        DateTimeOffset to,
        int stepMinutes,
        CancellationToken ct,
        bool withinSingleClinicDay = false
    );

    Task<IReadOnlyDictionary<Guid, SlotSearchResult>> SearchManyAsync(
        Guid clinic,
        IReadOnlyList<Guid> practitionerIds,
        Guid serviceId,
        DateTimeOffset from,
        DateTimeOffset to,
        int stepMinutes,
        CancellationToken ct
    );

    Task<SlotSearchResult> SearchForAppointmentAsync(
        Guid clinic,
        Appointment appointment,
        DateTimeOffset from,
        DateTimeOffset to,
        int stepMinutes,
        CancellationToken ct,
        bool withinSingleClinicDay = false
    );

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
