using System.Collections.Concurrent;
using GabineteFlow.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authorization;

namespace GabineteFlow.Api.Tenancy;

[AttributeUsage(AttributeTargets.Method)]
public sealed class RequireLegacyTenantScopeAttribute : Attribute;

/// <summary>Single-clinic mode (Tenancy:Enabled=false): scopes data access of a session bound to the
/// configured clinic to that clinic's organization. Other requests stay fail-closed.</summary>
public sealed class LegacyTenantScopeMiddleware(RequestDelegate next, IConfiguration configuration)
{
    // Clinic ownership is immutable (see ClinicOrganization), so a resolved mapping can be cached.
    private readonly ConcurrentDictionary<Guid, Guid> organizations = new();
    private readonly string clinic = Guid.TryParse(configuration["Clinic:Id"], out var id)
        ? id.ToString()
        : "";

    public async Task InvokeAsync(HttpContext http, ILegacyClinicOrganizationResolver resolver)
    {
        var tenantEndpoint =
            http.GetEndpoint()
                ?.Metadata.GetOrderedMetadata<IAuthorizeData>()
                .Any(a => a.Policy is "Clinic" or "Admin") == true
            || http.GetEndpoint()?.Metadata.GetMetadata<RequireLegacyTenantScopeAttribute>() is not null;
        if (!tenantEndpoint)
        {
            await next(http);
            return;
        }
        if (
            clinic.Length > 0
            && http.User.Identity?.IsAuthenticated == true
            && http.User.HasClaim("clinic_id", clinic)
        )
        {
            var clinicId = Guid.Parse(clinic);
            if (!organizations.TryGetValue(clinicId, out var organization))
            {
                organization = await resolver.ResolveAsync(clinicId, http.RequestAborted);
                if (organization != Guid.Empty)
                    organizations[clinicId] = organization;
            }
            if (organization != Guid.Empty)
                http.Features.Set(new LegacyTenantScope(organization));
        }
        await next(http);
    }
}
