using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Application.Abstractions;

public interface IInstallationSupportContact
{
    /// <summary>The platform's support contact configured in the Admin for this company, or null.</summary>
    Task<SupportContactView?> GetAsync(Guid organizationId, CancellationToken ct);
}
