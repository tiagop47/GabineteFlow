using System.Security.Claims;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using Microsoft.AspNetCore.Authorization;

namespace GabineteFlow.Api.Establishments;

public sealed class EstablishmentResolutionMiddleware(
    RequestDelegate next,
    ILogger<EstablishmentResolutionMiddleware> logger
)
{
    public const string HeaderName = "X-Establishment-Id";

    public async Task InvokeAsync(HttpContext http, IEstablishmentAccessService entitlements)
    {
        if (!IsTenantRequest(http))
        {
            await next(http);
            return;
        }

        var userId = http.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId))
        {
            await Reject(http, 403, "EstablishmentAccessDenied");
            return;
        }

        var header = await TryReadRequestedEstablishment(http);
        if (!header.Allowed)
        {
            return;
        }

        var requested = header.Requested;

        var resolution = await ResolveTenantAsync(http, entitlements, userId, requested);
        if (resolution is null)
        {
            return;
        }

        if (!await ApplyResolutionAsync(http, resolution, userId, requested))
        {
            return;
        }

        await next(http);
    }

    // Resolve only tenant-authorized endpoints, including readiness and OpenAPI.
    private static bool IsTenantRequest(HttpContext http)
    {
        return http.User.Identity?.IsAuthenticated == true
            && http.GetEndpoint()
                ?.Metadata.GetOrderedMetadata<IAuthorizeData>()
                .Any(a => a.Policy is "Clinic" or "Admin") == true;
    }

    private static async Task<(bool Allowed, Guid? Requested)> TryReadRequestedEstablishment(HttpContext http)
    {
        if (!http.Request.Headers.TryGetValue(HeaderName, out var values))
        {
            return (true, null);
        }

        if (values.Count != 1 || !Guid.TryParse(values[0], out var id) || id == Guid.Empty)
        {
            await Reject(http, 400, "InvalidEstablishmentId");
            return (false, null);
        }

        return (true, id);
    }

    private async Task<EstablishmentAccessResult?> ResolveTenantAsync(
        HttpContext http,
        IEstablishmentAccessService entitlements,
        string userId,
        Guid? requested
    )
    {
        EstablishmentAccessResult? resolution;
        try
        {
            resolution = await entitlements.ResolveContextAsync(userId, requested, http.RequestAborted);
        }
        catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Provider errors may contain credentials; log the type only.
            logger.LogWarning("Tenant resolution unavailable type={ErrorType}", ex.GetType().Name);
            await Reject(http, 503, "TenantAuthorizationUnavailable");
            return null;
        }

        // null means "503 already written"; a provider that returns nothing must still fail loudly.
        return resolution
            ?? throw new InvalidOperationException("Establishment resolution returned no result.");
    }

    private static async Task<bool> ApplyResolutionAsync(
        HttpContext http,
        EstablishmentAccessResult resolution,
        string userId,
        Guid? requested
    )
    {
        if (resolution.Status != EstablishmentAccessStatus.Authorized)
        {
            var (status, code) = resolution.Status switch
            {
                EstablishmentAccessStatus.SelectionRequired => (400, "EstablishmentSelectionRequired"),
                EstablishmentAccessStatus.SubscriptionRestricted => (403, "SubscriptionRestricted"),
                _ => (403, "EstablishmentAccessDenied"),
            };
            await Reject(
                http,
                status,
                code,
                resolution.Status == EstablishmentAccessStatus.SubscriptionRestricted
                    ? resolution.Reason
                    : null
            );
            return false;
        }

        var tenant = resolution.Context;
        if (!IsConsistentContext(tenant, userId, requested))
        {
            await Reject(http, 403, "EstablishmentAccessDenied");
            return false;
        }

        if (!tenant!.ActiveModules.Contains("Core"))
        {
            await Reject(http, 403, "ModuleNotLicensed");
            return false;
        }

        http.Features.Set(tenant);
        ScopePrincipal(http, tenant);
        return true;
    }

    private static bool IsConsistentContext(
        EstablishmentExecutionContext? tenant,
        string userId,
        Guid? requested
    )
    {
        return tenant is not null
            && tenant.OrganizationId != Guid.Empty
            && tenant.EstablishmentId != Guid.Empty
            && tenant.UserId == userId
            && (!requested.HasValue || requested == tenant.EstablishmentId)
            && tenant.UserRole is "Admin" or "Reception" or "Practitioner"
            && tenant.OrganizationRole is "Member" or "Leader";
    }

    // Replace role claims for this request; never persist establishment roles in the cookie.
    private static void ScopePrincipal(HttpContext http, EstablishmentExecutionContext tenant)
    {
        var principal = http.User.Clone();
        foreach (var identity in principal.Identities)
        {
            foreach (
                var claim in identity
                    .Claims.Where(c => c.Type == identity.RoleClaimType || c.Type == "clinic_id")
                    .ToArray()
            )
            {
                identity.RemoveClaim(claim);
            }
        }

        var scopedIdentity = (ClaimsIdentity)principal.Identity!;
        scopedIdentity.AddClaim(new Claim(scopedIdentity.RoleClaimType, tenant.UserRole));
        scopedIdentity.AddClaim(new Claim("clinic_id", tenant.EstablishmentId.ToString()));
        http.User = principal;
    }

    private static Task Reject(HttpContext http, int status, string code, string? reason = null)
    {
        return Results
            .Problem(
                statusCode: status,
                title: "Não foi possível autorizar o acesso ao estabelecimento.",
                extensions: new Dictionary<string, object?> { ["code"] = code, ["reason"] = reason }
            )
            .ExecuteAsync(http);
    }
}
