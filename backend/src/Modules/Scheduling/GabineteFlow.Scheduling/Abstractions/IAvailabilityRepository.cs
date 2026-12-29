using GabineteFlow.Application.Dtos;
using GabineteFlow.Scheduling.Availability;

namespace GabineteFlow.Scheduling.Abstractions;

public interface IAvailabilityRepository
{
    Task<AvailabilityView> GetAsync(Guid clinic, Guid practitioner, CancellationToken ct);

    Task<AvailabilityView> UpdateAsync(
        ClinicContext context,
        Guid practitioner,
        AvailabilityDefinition definition,
        CancellationToken ct
    );
}
