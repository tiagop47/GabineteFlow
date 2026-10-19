using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Api.Tenancy;

// Fail closed until the administrative provider is explicitly registered.
public sealed class UnavailableTenantEntitlementService : ITenantEntitlementService
{
    public Task<TenantResolution> ResolveContextAsync(
        string userId,
        Guid? establishmentId,
        CancellationToken ct
    ) => throw new InvalidOperationException("Tenant entitlement provider is not registered.");
}
