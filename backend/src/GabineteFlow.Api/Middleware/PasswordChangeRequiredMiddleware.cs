using GabineteFlow.Application.Security;
using Microsoft.AspNetCore.Authorization;

namespace GabineteFlow.Api.Middleware;

/// <summary>
/// An account whose password was set by someone else can only change it, read its session or sign out
/// until it has chosen its own password.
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
        if (
            context.Request.Path.StartsWithSegments("/api")
            && !(
                context.Request.Path.StartsWithSegments("/api/public")
                && context.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is not null
            )
            && context.User.Identity?.IsAuthenticated == true
            && context.User.HasClaim(x => x.Type == PasswordPolicy.MustChangeClaim)
            && !Allowed.Any(path => context.Request.Path.Equals(path, StringComparison.OrdinalIgnoreCase))
        )
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(
                new
                {
                    code = "password_change_required",
                    message = "Defina uma nova palavra-passe para continuar.",
                }
            );
            return;
        }
        await next(context);
    }
}
