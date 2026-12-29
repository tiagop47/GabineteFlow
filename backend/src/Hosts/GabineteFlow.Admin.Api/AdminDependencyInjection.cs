using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.RateLimiting;
using GabineteFlow.Admin.Api.Middleware;
using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Hosting;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Security;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Communications;
using GabineteFlow.Hosting;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Admin.Api;

public static class AdminDependencyInjection
{
    public static WebApplicationBuilder AddAdminDependencies(this WebApplicationBuilder builder)
    {
        builder.AddAdminDatabase();
        // Only the SMS credits wallet of the communications module (same database, schema "communications").
        // It also blocks every outbound HTTP client of the panel before it reaches a provider.
        builder.Services.AddCommunications(
            builder.Configuration,
            CommunicationsHost.Admin,
            builder.Configuration.GetConnectionString("Admin")
                ?? throw new InvalidOperationException("Configure ConnectionStrings__Admin.")
        );
        builder.AddDomainAndApplicationServices();
        builder.AddAdminSecurity();
        builder.AddWebServices();

        return builder;
    }

    public static void AddAdminDatabase(this WebApplicationBuilder builder)
    {
        var connectionString =
            builder.Configuration.GetConnectionString("Admin")
            ?? builder.Configuration.GetConnectionString("DefaultConnection")
            ?? builder.Configuration.GetConnectionString("Clinic")
            ?? builder.Configuration["Postgres:ConnectionString"];

        if (string.IsNullOrWhiteSpace(connectionString) && builder.Environment.IsDevelopment())
        {
            connectionString = HostingDefaults.LocalDevelopmentConnectionString(
                builder.Environment.ContentRootPath
            );
        }

        if (string.IsNullOrWhiteSpace(connectionString) && !builder.Environment.IsDevelopment())
        {
            throw new InvalidOperationException(
                "Configure a connection string 'Admin', 'DefaultConnection' ou 'Postgres:ConnectionString' para a administração central."
            );
        }

        connectionString ??=
            "Host=localhost;Port=55432;Database=gabineteflow;Username=gabineteflow;Password=password123";

        builder.Services.AddDbContext<AdminDbContext>(options =>
        {
            options.UseNpgsql(connectionString);
        });
    }

    public static void AddDomainAndApplicationServices(this WebApplicationBuilder builder)
    {
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddScoped<IAdminRepository, AdminRepository>();
        builder.Services.AddScoped<IAdminOrganizationRepository>(sp =>
            sp.GetRequiredService<IAdminRepository>()
        );
        builder.Services.AddScoped<IAdminSubscriptionRepository>(sp =>
            sp.GetRequiredService<IAdminRepository>()
        );
        builder.Services.AddScoped<IAdminAuthorizationRepository>(sp =>
            sp.GetRequiredService<IAdminRepository>()
        );
        builder.Services.AddScoped<IAdminAuditRepository>(sp => sp.GetRequiredService<IAdminRepository>());
        builder.Services.AddScoped<IAdminIntegrationRepository>(sp =>
            sp.GetRequiredService<IAdminRepository>()
        );
        builder.Services.AddScoped<IAdminTransactionRunner>(sp => sp.GetRequiredService<IAdminRepository>());
        builder.Services.AddScoped<IAdminTelemetryRepository>(sp =>
            sp.GetRequiredService<IAdminRepository>()
        );
        builder.Services.AddSingleton<IXdConnectionTester, MySqlXdConnectionTester>();
        builder.Services.AddScoped<SubscriptionAdminService>();
        builder.Services.AddIntegrationSecretProtection(builder.Configuration, builder.Environment);
        builder.Services.AddScoped<IntegrationSecretUpgradeService>();
        builder.Services.AddScoped<IntegrationAdminService>();
        builder
            .Services.AddHttpClient("USenditCredentials", client => client.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        builder.Services.AddScoped<ClinicAccountService>();
        builder.Services.AddScoped(sp => new AdminApplicationService(
            sp.GetRequiredService<IAdminRepository>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<SubscriptionAdminService>(),
            sp.GetRequiredService<IntegrationAdminService>(),
            sp.GetService<IDockerTelemetryService>()
        ));
        builder.Services.AddScoped<AdminReadService>();
        builder.Services.AddScoped<InstallationProvisioningService>();
        builder.Services.AddScoped<OrganizationLeaderAdministrationService>();
        builder.Services.AddScoped<BackupAdministrationService>();
        builder.Services.AddScoped<IDockerTelemetryService, DockerTelemetryService>();
        builder.Services.AddScoped<IPlatformErrorService, PlatformErrorService>();
        builder.Services.AddScoped<IRequestErrorRecorder>(sp =>
            sp.GetRequiredService<IPlatformErrorService>()
        );
        builder.Services.AddSingleton<PlatformErrorRetentionService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<PlatformErrorRetentionService>());
        builder.Services.AddScoped<IEstablishmentAccessService, EstablishmentAccessService>();
    }

    public static void AddAdminSecurity(this WebApplicationBuilder builder)
    {
        builder.Services.AddScoped<PlatformOwnerCredentials>();

        var protection = builder
            .Services.AddDataProtection()
            .SetApplicationName("GabineteFlow.Admin")
            .PersistKeysToFileSystem(
                new DirectoryInfo(
                    builder.Configuration["DataProtection:Path"]
                        ?? Path.Combine(builder.Environment.ContentRootPath, "keys")
                )
            );

        var certificatePath = builder.Configuration["DataProtection:CertificatePath"];
        if (!string.IsNullOrWhiteSpace(certificatePath))
        {
            protection.ProtectKeysWithCertificate(
                X509CertificateLoader.LoadPkcs12FromFile(
                    certificatePath,
                    builder.Configuration["DataProtection:CertificatePassword"],
                    X509KeyStorageFlags.EphemeralKeySet
                )
            );
        }
        else if (!builder.Environment.IsDevelopment())
        {
            throw new InvalidOperationException(
                "Configure DataProtection:CertificatePath para proteger as chaves administrativas."
            );
        }

        builder
            .Services.AddAuthentication(PlatformOwnerCredentials.Scheme)
            .AddCookie(
                PlatformOwnerCredentials.Scheme,
                options =>
                {
                    options.Cookie.Name = "__Host-GabineteFlow-Admin";
                    options.Cookie.Path = "/";
                    options.Cookie.HttpOnly = true;
                    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                    options.Cookie.SameSite = SameSiteMode.Strict;
                    options.ExpireTimeSpan = TimeSpan.FromHours(2);
                    options.SlidingExpiration = false;
                    options.Events.OnRedirectToLogin = ctx =>
                    {
                        if (ctx.Request.Path.StartsWithSegments("/admin/api"))
                        {
                            ctx.Response.StatusCode = 401;
                        }
                        else
                        {
                            ctx.Response.Redirect("/admin/login");
                        }

                        return Task.CompletedTask;
                    };
                    options.Events.OnRedirectToAccessDenied = ctx =>
                    {
                        if (ctx.Request.Path.StartsWithSegments("/admin/api"))
                        {
                            ctx.Response.StatusCode = 403;
                        }
                        else
                        {
                            ctx.Response.Redirect("/admin/login");
                        }

                        return Task.CompletedTask;
                    };
                    options.Events.OnValidatePrincipal = async ctx =>
                    {
                        var credentials =
                            ctx.HttpContext.RequestServices.GetRequiredService<PlatformOwnerCredentials>();
                        if (!await credentials.ValidateAsync(ctx.Principal, ctx.HttpContext.RequestAborted))
                        {
                            ctx.RejectPrincipal();
                            await ctx.HttpContext.SignOutAsync(PlatformOwnerCredentials.Scheme);
                        }
                    };
                }
            );

        builder.Services.AddAuthorization(options =>
        {
            var policy = new AuthorizationPolicyBuilder(PlatformOwnerCredentials.Scheme)
                .RequireAuthenticatedUser()
                .RequireRole(PlatformOwnerCredentials.Scheme)
                .Build();
            options.AddPolicy(PlatformOwnerCredentials.Scheme, policy);
            options.FallbackPolicy = policy;
        });

        builder.Services.AddAntiforgery(options =>
        {
            options.HeaderName = "X-CSRF-TOKEN";
            options.Cookie.Name = "__Host-GabineteFlow-Admin-CSRF";
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.HttpOnly = true;
        });

        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = 429;
            var loginLimit = builder.Environment.IsDevelopment() ? 120 : 15;
            options.AddPolicy(
                "admin-login",
                http =>
                    HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method)
                        ? RateLimitPartition.GetNoLimiter("no-limit-login-get")
                        : RateLimitPartition.GetFixedWindowLimiter(
                            HostingDefaults.ClientAddress(http),
                            _ => new FixedWindowRateLimiterOptions
                            {
                                PermitLimit = loginLimit,
                                Window = TimeSpan.FromMinutes(1),
                                QueueLimit = 0,
                            }
                        )
            );
        });
    }

    public static void AddWebServices(this WebApplicationBuilder builder)
    {
        builder.ConfigureForwardedHeaders();

        builder.Services.AddControllers().AddHttpProblems();
        builder.Services.AddSingleton<IPersistenceFailureClassifier, PersistenceFailureClassifier>();
        builder.Services.AddRazorPages(options =>
        {
            options.Conventions.AllowAnonymousToPage("/Login");
        });
        builder.Services.AddExceptionHandler<AdminExceptionHandler>();
    }

    public static async Task<bool> ExecuteAdminStartupAsync(this WebApplication app, string[] args)
    {
        if (args.Contains("--provision-admin"))
        {
            await using var scope = app.Services.CreateAsyncScope();
            var credentials = scope.ServiceProvider.GetRequiredService<PlatformOwnerCredentials>();
            var username =
                app.Configuration["PlatformOwner:Username"]
                ?? throw new InvalidOperationException("Configure PlatformOwner:Username.");
            var hash =
                app.Configuration["PlatformOwner:PasswordHash"]
                ?? throw new InvalidOperationException(
                    "Configure PlatformOwner:PasswordHash for explicit provisioning."
                );
            var created = await credentials.ProvisionAsync(username, hash);
            Console.WriteLine(
                created ? "Administrator created." : "Administrator already exists; credentials unchanged."
            );
            return true;
        }

        if (args.Contains("--reset-admin-password"))
        {
            await using var scope = app.Services.CreateAsyncScope();
            var credentials = scope.ServiceProvider.GetRequiredService<PlatformOwnerCredentials>();
            var username =
                app.Configuration["PlatformOwner:Username"]
                ?? throw new InvalidOperationException("Configure PlatformOwner:Username.");
            var hash =
                app.Configuration["PlatformOwner:PasswordHash"]
                ?? throw new InvalidOperationException(
                    "Configure PlatformOwner:PasswordHash (gere-o com --hash-admin-password)."
                );
            Console.WriteLine(
                await credentials.ResetFromServerAsync(username, hash)
                    ? "Password reposta; todas as sessões foram terminadas."
                    : "Administrador não encontrado; nada foi alterado."
            );
            return true;
        }

        var initialize = app.Configuration.GetValue<bool?>("Setup:InitializeOnStart") != false;
        if (args.Contains("--migrate") || (app.Environment.IsDevelopment() && initialize))
        {
            await using var scope = app.Services.CreateAsyncScope();
            var adminDb = scope.ServiceProvider.GetRequiredService<AdminDbContext>();
            await AdminSchemaGuard.EnsureOperationalSchemaReadyAsync(adminDb);
            await adminDb.Database.MigrateAsync();
            if (args.Contains("--migrate"))
            {
                return true;
            }

            var devPassword = HostingDefaults.LocalDevelopmentSetting(
                app.Environment.ContentRootPath,
                "ADMIN_DEV_PASSWORD"
            );
            if (app.Environment.IsDevelopment() && devPassword is not null)
            {
                await scope
                    .ServiceProvider.GetRequiredService<PlatformOwnerCredentials>()
                    .EnsureDevelopmentPasswordAsync(
                        app.Configuration["PlatformOwner:Username"] ?? "admin",
                        devPassword
                    );
            }
        }

        await using (var scope = app.Services.CreateAsyncScope())
        {
            await scope
                .ServiceProvider.GetRequiredService<IntegrationSecretUpgradeService>()
                .ProtectLegacyAsync(CancellationToken.None);
        }

        return false;
    }

    public static WebApplication UseAdminPipeline(this WebApplication app)
    {
        app.UseRequestCorrelation();
        app.UseExceptionHandler();
        app.UseWhen(
            ctx => ctx.Request.Path.StartsWithSegments("/admin/api"),
            branch =>
                branch.UseStatusCodePages(status =>
                    HttpProblems.WriteAsync(status.HttpContext, status.HttpContext.Response.StatusCode)
                )
        );
        app.UseForwardedHeaders();
        if (!app.Environment.IsDevelopment())
        {
            app.UseHsts();
        }

        app.UseHttpsRedirection();
        app.Use(
            async (http, next) =>
            {
                var headers = http.Response.Headers;
                headers.CacheControl = "no-cache, no-store";
                headers.Pragma = "no-cache";
                headers.XContentTypeOptions = "nosniff";
                // Only local scripts and server-rendered nonce-bearing blocks may execute.
                var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
                http.Items["CspNonce"] = nonce;
                headers.ContentSecurityPolicy =
                    $"default-src 'self'; script-src 'self' 'nonce-{nonce}'; script-src-attr 'none'; style-src 'self' 'unsafe-inline'; "
                    + "img-src 'self' data:; connect-src 'self'; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'";
                headers.XFrameOptions = "DENY";
                headers["Referrer-Policy"] = "no-referrer";
                headers["Permissions-Policy"] =
                    "camera=(), microphone=(), geolocation=(), payment=(), usb=()";
                await next();
            }
        );
        app.UseStaticFiles();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.Use(
            async (http, next) =>
            {
                if (
                    http.Request.Path.StartsWithSegments("/admin/api")
                    && !HttpMethods.IsGet(http.Request.Method)
                    && !HttpMethods.IsHead(http.Request.Method)
                    && !HttpMethods.IsOptions(http.Request.Method)
                )
                {
                    try
                    {
                        await http
                            .RequestServices.GetRequiredService<IAntiforgery>()
                            .ValidateRequestAsync(http);
                    }
                    catch (AntiforgeryValidationException)
                    {
                        await Results
                            .Problem(statusCode: 400, title: "Token CSRF inválido.")
                            .ExecuteAsync(http);
                        return;
                    }
                }

                await next();
            }
        );

        app.MapGet("/health/live", () => Results.Ok(new { status = "alive" })).AllowAnonymous();
        app.MapGet("/", () => Results.Redirect("/admin/metrics"));
        app.MapGet("/admin", () => Results.Redirect("/admin/metrics"));
        app.MapControllers();
        app.MapRazorPages();
        MvcValidationWarmup.Run(app.Services);

        return app;
    }
}
