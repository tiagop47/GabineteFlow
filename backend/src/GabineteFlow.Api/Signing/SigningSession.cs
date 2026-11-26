using System.Security.Claims;
using GabineteFlow.Application.Dtos;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace GabineteFlow.Api.Signing;

/// <summary>Isolated cookie of the tablet signing mode. It only authorizes /api/signing/session; team endpoints
/// use the default (Identity) scheme and never read it, and the team cookie never authorizes these endpoints.
/// No sliding expiration: the ticket ends with the request plus a short grace for the copy and the PIN exit.</summary>
public static class SigningSession
{
    public const string Scheme = "SigningSession";
    public const string CookieName = "__Host-GabineteFlow-Signing";
    public const string Clinic = "signing_clinic";
    public const string Session = "signing_session";

    public static void Configure(CookieAuthenticationOptions options)
    {
        options.Cookie.Name = CookieName;
        options.Cookie.HttpOnly = true;
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.Cookie.Path = "/";
        options.ExpireTimeSpan = TimeSpan.FromHours(1);
        options.SlidingExpiration = false;
        options.Events.OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
    }

    public static ClaimsPrincipal Principal(SigningSessionTicket ticket) =>
        new(
            new ClaimsIdentity(
                [
                    new(ClaimTypes.NameIdentifier, ticket.RequestId.ToString()),
                    new(Clinic, ticket.ClinicId.ToString()),
                    new(Session, ticket.SessionId.ToString()),
                ],
                Scheme
            )
        );

    public static SigningSessionClaims? Claims(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var request)
        && Guid.TryParse(user.FindFirstValue(Clinic), out var clinic)
        && Guid.TryParse(user.FindFirstValue(Session), out var session)
            ? new(request, clinic, session)
            : null;
}
