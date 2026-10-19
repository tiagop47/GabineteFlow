using System.Net;
using System.Security.Claims;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using GabineteFlow.Api.Middleware;
using GabineteFlow.Api.Tenancy;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Serilog;
using Serilog.Events;

namespace GabineteFlow.Api;

public static class DependencyInjection
{
    public static WebApplicationBuilder AddApiDependencies(this WebApplicationBuilder builder)
    {
        var tenancyEnabled = builder.Configuration.GetValue<bool>("Tenancy:Enabled");
        Guid.TryParse(builder.Configuration["Clinic:Id"], out var clinicId);
        if (!tenancyEnabled && clinicId == Guid.Empty)
            throw new InvalidOperationException("Configure Clinic__Id com um UUID estável do gabinete.");

        builder.ConfigureForwardedHeaders();
        builder.ConfigureLogging();
        builder.Services.AddInfrastructureServices(builder.Configuration);
        // Email, SMS and marketing: one module, same database (schema "communications"). Delivery stays off in
        // Communications:Delivery:Mode (Off by default) and only the provider of a ready channel is reachable over HTTP.
        builder.Services.AddCommunications(
            builder.Configuration,
            CommunicationsHost.Api,
            builder.Configuration.GetConnectionString("Clinic")!
        );
        builder.Services.AddScoped<ICommunicationsLicensing, CommunicationsLicensing>();
        builder.AddDatabaseAndTenancy(tenancyEnabled);
        builder.AddSecurityServices(tenancyEnabled, clinicId);
        builder.AddControllersAndSerialization();
        builder.AddApplicationServices(tenancyEnabled, clinicId);

        return builder;
    }

    public static void ConfigureForwardedHeaders(this WebApplicationBuilder builder)
    {
        builder.Services.Configure<ForwardedHeadersOptions>(options =>
        {
            var proxies = builder.Configuration.GetSection("Proxy:KnownProxies").Get<string[]>() ?? [];
            if (proxies.Length == 0)
                return;
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.ForwardLimit = 1;
            options.KnownProxies.Clear();
            options.KnownIPNetworks.Clear();
            foreach (var proxy in proxies)
                options.KnownProxies.Add(IPAddress.Parse(proxy));
        });
    }

    public static void ConfigureLogging(this WebApplicationBuilder builder)
    {
        builder.Host.UseSerilog(
            (_, logger) =>
                logger
                    .MinimumLevel.Information()
                    .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
                    .MinimumLevel.Override("Microsoft.EntityFrameworkCore", LogEventLevel.Fatal)
                    .Enrich.FromLogContext()
                    .WriteTo.Console(new Serilog.Formatting.Json.JsonFormatter())
        );
    }

    public static void AddDatabaseAndTenancy(this WebApplicationBuilder builder, bool tenancyEnabled)
    {
        var adminDbConn =
            builder.Configuration.GetConnectionString("Admin")
            ?? builder.Configuration.GetConnectionString("Clinic")
            ?? builder.Configuration.GetConnectionString("DefaultConnection")
            ?? builder.Configuration["Postgres:ConnectionString"];

        if (!string.IsNullOrWhiteSpace(adminDbConn))
        {
            builder.Services.AddDbContext<GabineteFlow.Admin.Core.Persistence.AdminDbContext>(options =>
                options.UseNpgsql(adminDbConn)
            );
            builder.Services.AddScoped<
                GabineteFlow.Admin.Core.Abstractions.IPlatformErrorService,
                GabineteFlow.Admin.Core.Services.PlatformErrorService
            >();
        }

        if (tenancyEnabled)
        {
            var entitlementsConnection = builder.Configuration.GetConnectionString("Entitlements");
            if (string.IsNullOrWhiteSpace(entitlementsConnection))
            {
                builder.Services.AddScoped<ITenantEntitlementService, UnavailableTenantEntitlementService>();
                builder.Services.AddScoped<IOrganizationModules, UnavailableOrganizationModules>();
            }
            else
            {
                builder.Services.AddScoped<IOrganizationModules>(sp => new DatabaseOrganizationModules(
                    entitlementsConnection,
                    sp.GetRequiredService<TimeProvider>()
                ));
                builder.Services.AddScoped<DatabaseTenantEntitlementService>(
                    sp => new DatabaseTenantEntitlementService(
                        entitlementsConnection,
                        sp.GetRequiredService<TimeProvider>()
                    )
                );
                builder.Services.AddScoped<ITenantEntitlementService>(sp =>
                    sp.GetRequiredService<DatabaseTenantEntitlementService>()
                );
                builder.Services.AddScoped<ITenantEstablishmentDirectory>(sp =>
                    sp.GetRequiredService<DatabaseTenantEntitlementService>()
                );
            }
            builder.Services.AddScoped<IXdIntegrationService, TenantAwareXdService>();
        }
        else
            builder.Services.AddScoped<IOrganizationModules, StandaloneOrganizationModules>();
    }

    public static void AddSecurityServices(
        this WebApplicationBuilder builder,
        bool tenancyEnabled,
        Guid clinicId
    )
    {
        builder
            .Services.AddIdentity<AppUser, IdentityRole>(o =>
            {
                o.Password.RequiredLength = 12;
                o.Lockout.MaxFailedAccessAttempts = 5;
                o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
            })
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddDefaultTokenProviders()
            .AddClaimsPrincipalFactory<ClinicClaimsFactory>();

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

        builder.Services.AddAuthorization(o =>
        {
            o.AddPolicy(
                "Clinic",
                p =>
                    p.RequireAuthenticatedUser()
                        .RequireAssertion(c =>
                            tenancyEnabled
                                ? c.Resource is HttpContext h
                                    && h.Features.Get<TenantExecutionContext>() is not null
                                : c.User.HasClaim("clinic_id", clinicId.ToString())
                        )
                        .RequireRole("Admin", "Reception", "Practitioner")
            );
            o.AddPolicy(
                "Admin",
                p =>
                    p.RequireAuthenticatedUser()
                        .RequireAssertion(c =>
                            tenancyEnabled
                                ? c.Resource is HttpContext h
                                    && h.Features.Get<TenantExecutionContext>() is not null
                                : c.User.HasClaim("clinic_id", clinicId.ToString())
                        )
                        .RequireRole("Admin")
            );
        });

        builder.Services.AddAntiforgery(o =>
        {
            o.HeaderName = "X-CSRF-TOKEN";
            o.Cookie.Name = "__Host-GabineteFlow-CSRF";
            o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            o.Cookie.SameSite = SameSiteMode.Strict;
        });

        builder.Services.AddRateLimiter(o =>
        {
            o.AddPolicy("smart-scheduling", ctx => RateLimitPartition.GetFixedWindowLimiter(
                ctx.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new() { PermitLimit = 60, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
            o.RejectionStatusCode = 429;
            o.OnRejected = (context, _) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                    context.HttpContext.Response.Headers.RetryAfter = (
                        (int)Math.Ceiling(retryAfter.TotalSeconds)
                    ).ToString(System.Globalization.CultureInfo.InvariantCulture);
                return ValueTask.CompletedTask;
            };
            o.AddPolicy(
                "communications",
                ctx =>
                    RateLimitPartition.GetFixedWindowLimiter(
                        ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)
                            ?? ctx.Connection.RemoteIpAddress?.ToString()
                            ?? "unknown",
                        _ =>
                            new()
                            {
                                PermitLimit = 30,
                                Window = TimeSpan.FromMinutes(1),
                                QueueLimit = 0,
                            }
                    )
            );
            // Public booking page: browsing slots, and the much rarer request submission.
            o.AddPolicy(
                "public-booking",
                ctx =>
                    RateLimitPartition.GetFixedWindowLimiter(
                        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                        _ =>
                            new()
                            {
                                PermitLimit = 60,
                                Window = TimeSpan.FromMinutes(1),
                                QueueLimit = 0,
                            }
                    )
            );
            o.AddPolicy(
                "public-booking-request",
                ctx =>
                    RateLimitPartition.GetFixedWindowLimiter(
                        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                        _ =>
                            new()
                            {
                                PermitLimit = 5,
                                Window = TimeSpan.FromMinutes(10),
                                QueueLimit = 0,
                            }
                    )
            );
            o.AddPolicy(
                "password-recovery",
                ctx =>
                    RateLimitPartition.GetFixedWindowLimiter(
                        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                        _ =>
                            new()
                            {
                                PermitLimit = 5,
                                Window = TimeSpan.FromMinutes(15),
                                QueueLimit = 0,
                            }
                    )
            );
            o.AddPolicy(
                "login",
                ctx =>
                    RateLimitPartition.GetFixedWindowLimiter(
                        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                        _ =>
                            new()
                            {
                                PermitLimit = 10,
                                Window = TimeSpan.FromMinutes(1),
                                QueueLimit = 0,
                            }
                    )
            );
        });
    }

    public static void AddControllersAndSerialization(this WebApplicationBuilder builder)
    {
        builder.Services.ConfigureHttpJsonOptions(o =>
            o.SerializerOptions.Converters.Add(new JsonStringEnumConverter())
        );
        builder.Services.AddOpenApi();
        builder.Services.AddProblemDetails();
        builder
            .Services.AddControllers(options =>
                options.Filters.Add<GabineteFlow.Api.Team.EmployeeAccessFilter>()
            )
            .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
    }

    public static void AddApplicationServices(
        this WebApplicationBuilder builder,
        bool tenancyEnabled,
        Guid clinicId
    )
    {
        builder.Services.AddScoped<IClinicApplicationService, ClinicApplication>();
        builder.Services.AddScoped<OnlineBookingService>();
        builder.Services.AddScoped<PatientPrivacyService>();
        // Only the running API cleans technical rows; Infrastructure itself registers no background work.
        builder.Services.AddSingleton<GabineteFlow.Infrastructure.Services.DataRetentionService>();
        builder.Services.AddHostedService(sp =>
            sp.GetRequiredService<GabineteFlow.Infrastructure.Services.DataRetentionService>()
        );
        builder.Services.AddScoped<GabineteFlow.Scheduling.SmartScheduling.Matching.WaitlistMatcher>();
        builder.Services.AddScoped<GabineteFlow.Infrastructure.Repositories.SmartSchedulingService>();
        builder.Services.AddScoped<ILegacyClinicOrganizationResolver, LegacyClinicOrganizationResolver>();
        builder.Services.AddScoped<
            IAvailabilityApplicationService,
            GabineteFlow.Application.Services.AvailabilityApplicationService
        >();
        builder.Services.AddScoped<
            ISlotApplicationService,
            GabineteFlow.Application.Services.SlotApplicationService
        >();
        builder.Services.AddScoped<GabineteFlow.Api.Team.TeamAdministrationService>();
        builder.Services.AddScoped<ClinicApplication>(sp =>
            (ClinicApplication)sp.GetRequiredService<IClinicApplicationService>()
        );
        builder.Services.AddScoped(sp =>
        {
            var http = sp.GetRequiredService<IHttpContextAccessor>().HttpContext;
            var principal = http?.User;
            var tenant = http?.Features.Get<TenantExecutionContext>();
            return new ClinicContext(
                tenancyEnabled ? tenant?.EstablishmentId ?? Guid.Empty : clinicId,
                principal?.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty
            );
        });
        builder.Services.AddHttpContextAccessor();
    }

    public static async Task<bool> ExecuteCliCommandsAsync(this WebApplication app, string[] args)
    {
        if (args.Contains("--seed-demo"))
            throw new InvalidOperationException(
                "O comando --seed-demo foi removido. Não foram criados dados nem contas."
            );
        var tenancyEnabled = app.Configuration.GetValue<bool>("Tenancy:Enabled");
        Guid.TryParse(app.Configuration["Clinic:Id"], out var clinicId);

        if (tenancyEnabled && (args.Contains("--bootstrap") || args.Contains("--initialize")))
            throw new InvalidOperationException("Use administrative provisioning in tenant mode.");

        if (args.Contains("--migrate"))
        {
            await using var scope = app.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.MigrateAsync();
            return true;
        }

        if (args.Contains("--bootstrap"))
        {
            await Setup.BootstrapAsync(app.Services, app.Configuration, clinicId);
            return true;
        }

        if (args.Contains("--initialize"))
        {
            await Setup.BootstrapAsync(app.Services, app.Configuration, clinicId, onlyWhenEmpty: true);
            return true;
        }

        if (DevelopmentStartup.Enabled(app.Environment, app.Configuration))
        {
            await Setup.BootstrapAsync(
                app.Services,
                app.Configuration,
                clinicId,
                onlyWhenEmpty: true,
                initialPassword: () =>
                {
                    var password = DevelopmentStartup.SaveInitialPassword(
                        app.Environment.ContentRootPath,
                        app.Configuration["Setup:Username"] ?? "admin"
                    );
                    app.Logger.LogInformation(
                        "Credenciais iniciais locais em .local/initial-admin.json na pasta da API."
                    );
                    return password;
                }
            );
        }

        return false;
    }

    public static WebApplication UseApiPipeline(this WebApplication app)
    {
        var tenancyEnabled = app.Configuration.GetValue<bool>("Tenancy:Enabled");

        app.UseForwardedHeaders();
        app.UseMiddleware<ExcecoesMiddleware>();
        if (!app.Environment.IsDevelopment())
            app.UseHsts();
        app.UseHttpsRedirection();
        app.UseSecurityHeaders();
        app.Use(
            async (ctx, next) =>
            {
                if (
                    ctx.Request.Path.StartsWithSegments("/recuperar-acesso")
                    || ctx.Request.Path.StartsWithSegments("/repor-palavra-passe")
                    || ctx.Request.Path.StartsWithSegments("/api/auth/forgot-password")
                    || ctx.Request.Path.StartsWithSegments("/api/auth/reset-password")
                )
                {
                    ctx.Response.Headers.CacheControl = "no-store";
                    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
                }
                await next();
            }
        );
        app.UseDefaultFiles();
        app.UseStaticFiles();
        app.UseRouting();
        app.UseAuthentication();
        if (tenancyEnabled)
            app.UseMiddleware<EstablishmentResolutionMiddleware>();
        else
            app.UseMiddleware<LegacyTenantScopeMiddleware>();
        app.UseAuthorization();
        app.UseRateLimiter();

        app.Use(
            async (ctx, next) =>
            {
                if (
                    ctx.Request.Path.StartsWithSegments("/api")
                    && !HttpMethods.IsGet(ctx.Request.Method)
                    && !HttpMethods.IsHead(ctx.Request.Method)
                    && !HttpMethods.IsOptions(ctx.Request.Method)
                )
                {
                    await ctx.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(ctx);
                }
                await next();
            }
        );

        app.MapGet("/health/live", () => Results.Ok(new { status = "alive" })).AllowAnonymous();

        app.MapGet(
                "/health/ready",
                async (ApplicationDbContext db, CancellationToken ct) =>
                    await db.Database.CanConnectAsync(ct)
                        ? Results.Ok(new { status = "ready" })
                        : Results.StatusCode(503)
            )
            .RequireAuthorization("Admin");

        if (app.Environment.IsDevelopment())
        {
            app.MapOpenApi().RequireAuthorization("Admin");
        }

        app.MapControllers();
        app.Map("/api/{**path}", () => Results.NotFound()).RequireAuthorization("Clinic");
        app.MapFallbackToFile("index.html");

        return app;
    }
}

/// <summary>The module sends only for organizations that bought "Communications".</summary>
internal sealed class CommunicationsLicensing(IOrganizationModules modules) : ICommunicationsLicensing
{
    public Task<bool> IsLicensedAsync(Guid organizationId, CancellationToken ct) =>
        modules.HasModuleAsync(organizationId, "Communications", ct);

    public Task<bool> IsChannelLicensedAsync(Guid organizationId, string channel, CancellationToken ct) =>
        channel switch {
            "sms" => modules.HasModuleAsync(organizationId, "Sms", ct),
            "email" => modules.HasModuleAsync(organizationId, "Email", ct),
            _ => Task.FromResult(false),
        };
}
