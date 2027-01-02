using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography.X509Certificates;
using System.Threading.RateLimiting;
using GabineteFlow.Api.PatientPortal;
using GabineteFlow.Api.Signing;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Security;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Hosting;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;

namespace GabineteFlow.Api;

public static partial class DependencyInjection
{
    public static void AddSecurityServices(this WebApplicationBuilder builder)
    {
        builder
            .Services.AddIdentity<AppUser, IdentityRole>(o =>
            {
                // Built-in checks off: PasswordPolicyValidator applies PasswordPolicy (also used by the Admin panel).
                o.Password.RequiredLength = PasswordPolicy.MinimumLength;
                o.Password.RequireLowercase = false;
                o.Password.RequireNonAlphanumeric = false;
                o.Password.RequireUppercase = false;
                o.Password.RequireDigit = false;
                o.Lockout.MaxFailedAccessAttempts = 5;
                o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
            })
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddPasswordValidator<PasswordPolicyValidator>()
            .AddDefaultTokenProviders()
            .AddClaimsPrincipalFactory<ClinicClaimsFactory>();

        builder.Services.AddScoped<IPatientPortalIdentity, PatientPortalIdentity>();
        builder
            .Services.AddAuthentication()
            .AddCookie(PatientPortalSession.Scheme, PatientPortalSession.Configure)
            .AddCookie(SigningSession.Scheme, SigningSession.Configure);

        builder.Services.Configure<DataProtectionTokenProviderOptions>(o =>
            o.TokenLifespan = TimeSpan.FromMinutes(30)
        );

        builder.Services.ConfigureApplicationCookie(o =>
        {
            o.Cookie.Name = "__Host-GabineteFlow";
            o.Cookie.HttpOnly = true;
            o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            o.Cookie.SameSite = SameSiteMode.Strict;
            o.ExpireTimeSpan = TimeSpan.FromHours(8);
            o.SlidingExpiration = false;
            o.Events.OnRedirectToLogin = ctx =>
            {
                ctx.Response.StatusCode = 401;
                return Task.CompletedTask;
            };
            o.Events.OnRedirectToAccessDenied = ctx =>
            {
                ctx.Response.StatusCode = 403;
                return Task.CompletedTask;
            };
        });

        builder.Services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.Zero);

        var dataProtection = builder
            .Services.AddDataProtection()
            .SetApplicationName("GabineteFlow")
            .PersistKeysToFileSystem(
                new DirectoryInfo(
                    builder.Configuration["DataProtection:Path"]
                        ?? Path.Combine(builder.Environment.ContentRootPath, "keys")
                )
            );

        if (builder.Configuration["DataProtection:CertificatePath"] is { Length: > 0 } certificatePath)
        {
            dataProtection.ProtectKeysWithCertificate(
                X509CertificateLoader.LoadPkcs12FromFile(
                    certificatePath,
                    builder.Configuration["DataProtection:CertificatePassword"],
                    X509KeyStorageFlags.EphemeralKeySet
                )
            );
        }

        builder
            .Services.AddAuthorizationBuilder()
            .AddPolicy(
                "Clinic",
                p =>
                    p.RequireAuthenticatedUser()
                        .RequireAssertion(c =>
                            c.Resource is HttpContext h
                            && h.Features.Get<EstablishmentExecutionContext>() is not null
                        )
                        .RequireRole("Admin", "Reception", "Practitioner")
            )
            .AddPolicy(
                "Admin",
                p =>
                    p.RequireAuthenticatedUser()
                        .RequireAssertion(c =>
                            c.Resource is HttpContext h
                            && h.Features.Get<EstablishmentExecutionContext>() is not null
                        )
                        .RequireRole("Admin")
            );

        builder.Services.AddAntiforgery(o =>
        {
            o.HeaderName = "X-CSRF-TOKEN";
            o.Cookie.Name = "__Host-GabineteFlow-CSRF";
            o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            o.Cookie.SameSite = SameSiteMode.Strict;
        });

        builder.Services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = 429;
            o.OnRejected = (context, _) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter = (
                        (int)Math.Ceiling(retryAfter.TotalSeconds)
                    ).ToString(CultureInfo.InvariantCulture);
                }

                return ValueTask.CompletedTask;
            };

            static string UserOrAddress(HttpContext ctx)
            {
                return ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)
                    ?? HostingDefaults.ClientAddress(ctx);
            }

            o.AddFixedWindowPolicy("smart-scheduling", 60, TimeSpan.FromMinutes(1), UserOrAddress);
            // Series preview runs a conflict query per slot (up to 24) on every call.
            o.AddFixedWindowPolicy("appointment-series-preview", 30, TimeSpan.FromMinutes(1), UserOrAddress);
            o.AddFixedWindowPolicy("communications", 30, TimeSpan.FromMinutes(1), UserOrAddress);
            // Public booking page: browsing slots, and the much rarer request submission.
            o.AddFixedWindowPolicy("public-booking", 60, TimeSpan.FromMinutes(1));
            o.AddFixedWindowPolicy("public-appointment-confirmation", 30, TimeSpan.FromMinutes(1));
            o.AddFixedWindowPolicy("public-waitlist-offer", 30, TimeSpan.FromMinutes(1));
            o.AddFixedWindowPolicy("public-booking-request", 5, TimeSpan.FromMinutes(10), UserOrAddress);
            o.AddFixedWindowPolicy("login", 10, TimeSpan.FromMinutes(1));
            o.AddFixedWindowPolicy("patient-portal-link", 5, TimeSpan.FromMinutes(1));
            o.AddFixedWindowPolicy("patient-portal-redeem", 10, TimeSpan.FromMinutes(1));
            o.AddFixedWindowPolicy("patient-portal-pre-intake", 30, TimeSpan.FromMinutes(1), UserOrAddress);
            // Tablet signing: opening by secret per address; the session and the PIN exit per signing request.
            o.AddFixedWindowPolicy("signing-open", 10, TimeSpan.FromMinutes(1));
            o.AddFixedWindowPolicy("signing-session", 60, TimeSpan.FromMinutes(1), UserOrAddress);
            o.AddFixedWindowPolicy("signing-unlock", 10, TimeSpan.FromMinutes(1), UserOrAddress);
        });
    }
}
