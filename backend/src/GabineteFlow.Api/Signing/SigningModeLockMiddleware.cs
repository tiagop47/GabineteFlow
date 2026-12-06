using GabineteFlow.Admin.Core.Hosting;
using GabineteFlow.Application.Abstractions;
using Microsoft.AspNetCore.Authentication;

namespace GabineteFlow.Api.Signing;

/// <summary>On the reception tablet the team cookie stays in the browser during signing. While the request also
/// carries a SigningSession cookie for a tablet that has not exited signing mode, team routes answer 423.
/// The request may already be expired or remotely cancelled when staff use the PIN to exit.</summary>
public sealed class SigningModeLockMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path;
        if (
            !path.StartsWithSegments("/api")
            || path.StartsWithSegments("/api/signing/session")
            || path.Equals("/api/auth/csrf", StringComparison.OrdinalIgnoreCase)
            || !context.Request.Cookies.ContainsKey(SigningSession.CookieName)
        )
        {
            await next(context);
            return;
        }

        var result = await context.AuthenticateAsync(SigningSession.Scheme);
        if (
            result.Succeeded
            && SigningSession.Claims(result.Principal) is { } claims
            && await context
                .RequestServices.GetRequiredService<IDocumentSigningService>()
                .IsTabletLockedAsync(claims, context.RequestAborted)
        )
        {
            await HttpProblems.WriteAsync(
                context,
                StatusCodes.Status423Locked,
                "O dispositivo está em modo assinatura. Saia com o PIN de um colaborador.",
                code: "SigningModeActive"
            );
            return;
        }

        // A stale signing cookie must not re-lock a tablet that has already exited signing mode.
        await context.SignOutAsync(SigningSession.Scheme);
        await next(context);
    }
}
