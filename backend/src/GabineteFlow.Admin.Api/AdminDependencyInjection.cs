using System.Net;
using System.Security.Claims;
using System.Security.Cryptography.X509Certificates;
using System.Threading.RateLimiting;
using GabineteFlow.Admin.Api.Middleware;
using GabineteFlow.Admin.Api.Security;
using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Application.Abstractions;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using GabineteFlow.Communications;
using Microsoft.AspNetCore.HttpOverrides;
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
            var root = new DirectoryInfo(builder.Environment.ContentRootPath);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "compose.yaml")))
                root = root.Parent;
            var envFile = root is null ? null : Path.Combine(root.FullName, ".env");
            var password = Environment.GetEnvironmentVariable("POSTGRES_PASSWORD");
            if (string.IsNullOrWhiteSpace(password) && envFile is not null && File.Exists(envFile))
            {
                password = File.ReadLines(envFile)
                    .Select(line => line.Trim())
                    .FirstOrDefault(line => line.StartsWith("POSTGRES_PASSWORD=", StringComparison.Ordinal))
                    ?["POSTGRES_PASSWORD=".Length..]?.Trim()
                    .Trim('"', '\'');
            }
            password = string.IsNullOrWhiteSpace(password) ? "password123" : password;
            connectionString = new Npgsql.NpgsqlConnectionStringBuilder
            {
                Host = "localhost",
                Port = 55432,
                Database = "gabineteflow",
                Username = "gabineteflow",
                Password = password,
            }.ConnectionString;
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
        builder.Services.AddScoped<SubscriptionAdminService>();
        builder.Services.AddScoped<IntegrationAdminService>();
        builder.Services.AddScoped<AdminApplicationService>();
        builder.Services.AddScoped<BackupAdministrationService>();
        builder.Services.AddScoped<IDockerTelemetryService, DockerTelemetryService>();
        builder.Services.AddScoped<IPlatformErrorService, PlatformErrorService>();
        builder.Services.AddScoped<ITenantEntitlementService, TenantEntitlementService>();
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
                            ctx.Response.StatusCode = 401;
                        else
                            ctx.Response.Redirect("/admin/login");
                        return Task.CompletedTask;
                    };
                    options.Events.OnRedirectToAccessDenied = ctx =>
                    {
                        if (ctx.Request.Path.StartsWithSegments("/admin/api"))
                            ctx.Response.StatusCode = 403;
                        else
                            ctx.Response.Redirect("/admin/login");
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
            options.AddPolicy(
                "admin-login",
                http =>
                {
                    if (HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method))
                    {
                        return RateLimitPartition.GetNoLimiter("no-limit-login-get");
                    }

                    var limit = builder.Environment.IsDevelopment() ? 120 : 15;
                    var clientKey = http.Connection.RemoteIpAddress?.ToString() ?? "unknown";

                    return RateLimitPartition.GetFixedWindowLimiter(
                        clientKey,
                        _ =>
                            new()
                            {
                                PermitLimit = limit,
                                Window = TimeSpan.FromMinutes(1),
                                QueueLimit = 0,
                            }
                    );
                }
            );
        });
    }

    public static void AddWebServices(this WebApplicationBuilder builder)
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

        builder.Services.AddControllers();
        builder.Services.AddRazorPages(options =>
        {
            options.Conventions.AllowAnonymousToPage("/Login");
        });
        builder.Services.AddExceptionHandler<AdminExceptionHandler>();
        builder.Services.AddProblemDetails();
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
        var initialize = app.Configuration.GetValue<bool?>("Setup:InitializeOnStart") != false;
        if (args.Contains("--migrate") || (app.Environment.IsDevelopment() && initialize))
        {
            await using var scope = app.Services.CreateAsyncScope();
            var adminDb = scope.ServiceProvider.GetRequiredService<AdminDbContext>();
            await adminDb.Database.MigrateAsync();
            if (args.Contains("--migrate"))
                return true;
        }

        return false;
    }

    public static WebApplication UseAdminPipeline(this WebApplication app)
    {
        app.UseExceptionHandler();
        app.UseForwardedHeaders();
        if (!app.Environment.IsDevelopment())
            app.UseHsts();
        app.UseHttpsRedirection();
        app.Use(
            async (http, next) =>
            {
                var headers = http.Response.Headers;
                headers.CacheControl = "no-cache, no-store";
                headers.Pragma = "no-cache";
                headers.XContentTypeOptions = "nosniff";
                // The pages use the Tailwind CDN and inline scripts; nothing else may load or frame them.
                headers.ContentSecurityPolicy =
                    "default-src 'self'; script-src 'self' 'unsafe-inline' https://cdn.tailwindcss.com; style-src 'self' 'unsafe-inline'; "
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

        return app;
    }
}
