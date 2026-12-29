using System.Security.Claims;
using GabineteFlow.Application.Dtos;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace GabineteFlow.Api.Signing;

/// <summary>
///     Isolated cookie of the tablet signing mode. It only authorizes /api/signing/session; team endpoints
///     use the default (Identity) scheme and never read it, and the team cookie never authorizes these endpoints.
///     No sliding expiration: the opening endpoint sets the ticket lifetime from the team cookie options.
/// </summary>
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

    public static ClaimsPrincipal Principal(SigningSessionTicket ticket)
    {
        return new ClaimsPrincipal(
            new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.NameIdentifier, ticket.RequestId.ToString()),
                    new Claim(Clinic, ticket.ClinicId.ToString()),
                    new Claim(Session, ticket.SessionId.ToString()),
                ],
                Scheme
            )
        );
    }

    public static SigningSessionClaims? Claims(ClaimsPrincipal user)
    {
        return
            Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var request)
            && Guid.TryParse(user.FindFirstValue(Clinic), out var clinic)
            && Guid.TryParse(user.FindFirstValue(Session), out var session)
            ? new SigningSessionClaims(request, clinic, session)
            : null;
    }
}
