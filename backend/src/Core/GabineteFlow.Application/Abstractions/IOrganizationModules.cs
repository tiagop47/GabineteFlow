namespace GabineteFlow.Application.Abstractions;

/// <summary>Licensing check for requests without a signed-in user (public booking page).</summary>
public interface IOrganizationModules
{
    Task<bool> HasModuleAsync(Guid organizationId, string module, CancellationToken ct);
}
