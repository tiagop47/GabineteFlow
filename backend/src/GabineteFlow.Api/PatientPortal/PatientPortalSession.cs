using System.Security.Claims;
using GabineteFlow.Application.Abstractions;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace GabineteFlow.Api.PatientPortal;

public static class PatientPortalSession
{
    public const string Scheme = "PatientPortal";
    public const string Stamp = "portal_stamp_v2";
    public const string Clinic = "portal_clinic";

    /// <summary>Mailbox proven by the redeemed link, kept only inside the protected session cookie.</summary>
    public const string VerifiedEmail = "portal_email_v1";

    /// <summary>Self-submitted contact kept only inside the protected session cookie for the active session.</summary>
    public const string OwnName = "portal_name_v1";
    public const string OwnPhone = "portal_phone_v1";

    public static void Configure(CookieAuthenticationOptions options)
    {
        options.Cookie.Name = "__Host-GabineteFlow-Patient";
        options.Cookie.HttpOnly = true;
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = false;
        options.Events.OnValidatePrincipal = async context =>
        {
            var principal = context.Principal;
            if (
                principal?.FindFirstValue(ClaimTypes.NameIdentifier) is not { } id
                || principal.FindFirstValue(Stamp) is not { } stamp
                || !Guid.TryParse(principal.FindFirstValue(Clinic), out var clinicId)
                || !await context
                    .HttpContext.RequestServices.GetRequiredService<IPatientPortalIdentity>()
                    .IsCurrentAsync(clinicId, id, stamp)
            )
                context.RejectPrincipal();
        };
        options.Events.OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
    }
}
