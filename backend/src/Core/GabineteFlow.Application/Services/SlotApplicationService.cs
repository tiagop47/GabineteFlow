using GabineteFlow.Application.Abstractions;
using GabineteFlow.Scheduling.Abstractions;
using GabineteFlow.Scheduling.Services;

namespace GabineteFlow.Application.Services;

public sealed class SlotApplicationService(ISlotRepository slots) : ISlotApplicationService
{
    public Task<SlotSearchResult> SearchAsync(
        Guid clinicId,
        Guid practitionerId,
        Guid serviceId,
        string from,
        string to,
        int stepMinutes,
        CancellationToken ct
    )
    {
        return slots.SearchAsync(
            clinicId,
            practitionerId,
            serviceId,
            AppointmentApplication.ParseInstant(from),
            AppointmentApplication.ParseInstant(to),
            stepMinutes,
            ct
        );
    }
}
