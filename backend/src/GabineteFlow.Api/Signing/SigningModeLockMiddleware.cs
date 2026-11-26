using GabineteFlow.Admin.Core.Hosting;
using GabineteFlow.Application.Abstractions;
using Microsoft.AspNetCore.Authentication;

namespace GabineteFlow.Api.Signing;

/// <summary>On the reception tablet the team cookie stays in the browser during signing. While the request also
/// carries a current SigningSession cookie, every other API answers 423, so the client cannot reach patient data;
/// only the PIN exit (which removes the cookie) gives the team session back. A cookie that no longer names an
/// existing session is removed and ignored.</summary>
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
                .IsSessionCookieCurrentAsync(claims, context.RequestAborted)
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

        // Expired, tampered or orphaned cookie: drop it so it stops travelling with team requests.
        await context.SignOutAsync(SigningSession.Scheme);
        await next(context);
    }
}
