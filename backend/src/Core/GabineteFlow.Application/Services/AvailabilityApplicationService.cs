using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Scheduling.Abstractions;
using GabineteFlow.Scheduling.Availability;

namespace GabineteFlow.Application.Services;

public sealed class AvailabilityApplicationService(IAvailabilityRepository repository)
    : IAvailabilityApplicationService
{
    public Task<AvailabilityView> GetAsync(Guid clinicId, Guid practitionerId, CancellationToken ct)
    {
        return repository.GetAsync(clinicId, practitionerId, ct);
    }

    public Task<AvailabilityView> UpdateAsync(
        ClinicContext context,
        Guid practitionerId,
        AvailabilityDefinition definition,
        CancellationToken ct
    )
    {
        return repository.UpdateAsync(context, practitionerId, definition, ct);
    }
}
