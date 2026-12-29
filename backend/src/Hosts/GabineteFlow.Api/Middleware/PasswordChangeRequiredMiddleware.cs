using GabineteFlow.Api.PatientPortal;
using GabineteFlow.Api.Signing;
using GabineteFlow.Application.Security;
using GabineteFlow.Hosting;
using Microsoft.AspNetCore.Authorization;

namespace GabineteFlow.Api.Middleware;

/// <summary>
///     An account whose password was set by someone else can only change it, read its session or sign out
///     until it has chosen its own password.
/// </summary>
public sealed class PasswordChangeRequiredMiddleware(RequestDelegate next)
{
    private static readonly string[] Allowed =
    [
        "/api/auth/me",
        "/api/auth/csrf",
        "/api/auth/logout",
        "/api/auth/change-password",
        "/api/auth/establishments",
    ];

    public async Task InvokeAsync(HttpContext context)
    {
        var isPatientPortalSession =
            context.Request.Path.StartsWithSegments("/api/patient-portal/session")
            || context
                .GetEndpoint()
                ?.Metadata.GetOrderedMetadata<IAuthorizeData>()
                .Any(a =>
                    a.AuthenticationSchemes == PatientPortalSession.Scheme
                    || a.AuthenticationSchemes == SigningSession.Scheme
                ) == true;
        if (
            !isPatientPortalSession
            && context.Request.Path.StartsWithSegments("/api")
            && !(
                context.Request.Path.StartsWithSegments("/api/public")
                && context.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is not null
            )
            && context.User.Identity?.IsAuthenticated == true
            && context.User.HasClaim(x => x.Type == PasswordPolicy.MustChangeClaim)
            && !Allowed.Any(path => context.Request.Path.Equals(path, StringComparison.OrdinalIgnoreCase))
        )
        {
            await HttpProblems.WriteAsync(
                context,
                StatusCodes.Status403Forbidden,
                "Defina uma nova palavra-passe para continuar.",
                code: "password_change_required"
            );
            return;
        }

        await next(context);
    }
}
