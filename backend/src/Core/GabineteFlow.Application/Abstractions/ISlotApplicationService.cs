using GabineteFlow.Scheduling.Abstractions;

namespace GabineteFlow.Application.Abstractions;

public interface ISlotApplicationService
{
    Task<SlotSearchResult> SearchAsync(
        Guid clinicId,
        Guid practitionerId,
        Guid serviceId,
        string from,
        string to,
        int stepMinutes,
        CancellationToken ct
    );
}
