using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Application.Abstractions;

public interface IActiveStaffProfileResolver
{
    Task<ActiveStaffProfile?> ResolveAsync(
        string userId,
        Guid clinicId,
        Guid? organizationId,
        CancellationToken ct
    );
}
