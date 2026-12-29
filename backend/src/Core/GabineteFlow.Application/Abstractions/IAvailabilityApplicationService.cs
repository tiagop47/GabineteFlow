using GabineteFlow.Application.Dtos;
using GabineteFlow.Scheduling.Availability;

namespace GabineteFlow.Application.Abstractions;

public interface IAvailabilityApplicationService
{
    Task<AvailabilityView> GetAsync(Guid clinicId, Guid practitionerId, CancellationToken ct);

    Task<AvailabilityView> UpdateAsync(
        ClinicContext context,
        Guid practitionerId,
        AvailabilityDefinition definition,
        CancellationToken ct
    );
}
