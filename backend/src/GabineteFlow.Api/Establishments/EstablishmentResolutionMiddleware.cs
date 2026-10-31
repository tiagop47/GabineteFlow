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
        // Resolve only tenant-authorized endpoints, including readiness and OpenAPI.
        var tenantEndpoint =
            http.GetEndpoint()
                ?.Metadata.GetOrderedMetadata<IAuthorizeData>()
                .Any(a => a.Policy is "Clinic" or "Admin") == true;
        if (!tenantEndpoint || http.User.Identity?.IsAuthenticated != true)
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

        Guid? requested = null;
        if (http.Request.Headers.TryGetValue(HeaderName, out var values))
        {
            if (values.Count != 1 || !Guid.TryParse(values[0], out var id) || id == Guid.Empty)
            {
                await Reject(http, 400, "InvalidEstablishmentId");
                return;
            }

            requested = id;
        }

        EstablishmentAccessResult resolution;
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
            return;
        }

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
            return;
        }

        var tenant = resolution.Context;
        if (
            tenant is null
            || tenant.OrganizationId == Guid.Empty
            || tenant.EstablishmentId == Guid.Empty
            || tenant.UserId != userId
            || (requested.HasValue && requested != tenant.EstablishmentId)
            || tenant.UserRole is not ("Admin" or "Reception" or "Practitioner")
            || tenant.OrganizationRole is not ("Member" or "Leader")
        )
        {
            await Reject(http, 403, "EstablishmentAccessDenied");
            return;
        }

        if (!tenant.ActiveModules.Contains("Core"))
        {
            await Reject(http, 403, "ModuleNotLicensed");
            return;
        }

        http.Features.Set(tenant);
        // Replace role claims for this request; never persist establishment roles in the cookie.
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
        await next(http);
    }

    private static Task Reject(HttpContext http, int status, string code, string? reason = null) =>
        Results
            .Problem(
                statusCode: status,
                title: "Não foi possível autorizar o acesso ao estabelecimento.",
                extensions: new Dictionary<string, object?> { ["code"] = code, ["reason"] = reason }
            )
            .ExecuteAsync(http);
}
