using System.Net;
using System.Security.Claims;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using GabineteFlow.Api;
using GabineteFlow.Api.Middleware;
using GabineteFlow.Api.Tenancy;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Serilog;
using Serilog.Events;

var builder = WebApplication.CreateBuilder(args);
var tenancyEnabled = builder.Configuration.GetValue<bool>("Tenancy:Enabled");
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    var proxies = builder.Configuration.GetSection("Proxy:KnownProxies")
        .Get<string[]>() ?? [];
    if (proxies.Length == 0)
        return;
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.ForwardLimit = 1;
    options.KnownProxies.Clear();
    options.KnownIPNetworks.Clear();
    foreach (var proxy in proxies)
        options.KnownProxies.Add(IPAddress.Parse(proxy));
});
await DevelopmentStartup.ConfigureAsync(builder);
builder.Host.UseSerilog((_, logger) =>
    logger
        .MinimumLevel.Information()
        .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
        .MinimumLevel.Override("Microsoft.EntityFrameworkCore", LogEventLevel.Fatal)
        .Enrich.FromLogContext()
        .WriteTo.Console(new Serilog.Formatting.Json.JsonFormatter())
);
Guid.TryParse(builder.Configuration["Clinic:Id"], out var clinicId);
if (!tenancyEnabled && clinicId == Guid.Empty)
    throw new InvalidOperationException("Configure Clinic__Id com um UUID estável do gabinete.");
builder.Services.AddInfrastructureServices(builder.Configuration);
if (tenancyEnabled)
{
    var entitlementsConnection = builder.Configuration.GetConnectionString("Entitlements")
        ?? (builder.Environment.IsDevelopment() ? builder.Configuration.GetConnectionString("Clinic") : null);
    if (string.IsNullOrWhiteSpace(entitlementsConnection))
        builder.Services.AddScoped<ITenantEntitlementService, UnavailableTenantEntitlementService>();
    else
    {
        builder.Services.AddScoped<DatabaseTenantEntitlementService>(sp =>
            new DatabaseTenantEntitlementService(entitlementsConnection, sp.GetRequiredService<TimeProvider>()));
        builder.Services.AddScoped<ITenantEntitlementService>(sp => sp.GetRequiredService<DatabaseTenantEntitlementService>());
        builder.Services.AddScoped<ITenantEstablishmentDirectory>(sp => sp.GetRequiredService<DatabaseTenantEntitlementService>());
    }
    builder.Services.AddScoped<IXdIntegrationService, UnavailableTenantXdService>();
}
builder
    .Services.AddIdentity<AppUser, IdentityRole>(o =>
    {
        if (builder.Environment.IsDevelopment())
        {
            o.Password.RequireDigit = false;
            o.Password.RequireLowercase = false;
            o.Password.RequireUppercase = false;
            o.Password.RequireNonAlphanumeric = false;
            o.Password.RequiredLength = 4;
        }
        else
        {
            o.Password.RequiredLength = 12;
        }
        o.Lockout.MaxFailedAccessAttempts = 5;
        o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
    })
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddDefaultTokenProviders()
    .AddClaimsPrincipalFactory<ClinicClaimsFactory>();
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
builder.Services.Configure<SecurityStampValidatorOptions>(o =>
    o.ValidationInterval = TimeSpan.FromMinutes(5)
);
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
    dataProtection.ProtectKeysWithCertificate(
        X509CertificateLoader.LoadPkcs12FromFile(
            certificatePath,
            builder.Configuration["DataProtection:CertificatePassword"],
            X509KeyStorageFlags.EphemeralKeySet
        )
    );
builder.Services.AddAuthorization(o =>
{
    o.AddPolicy(
        "Clinic",
        p =>
            p.RequireAuthenticatedUser()
                .RequireAssertion(c => tenancyEnabled
                    ? c.Resource is HttpContext h && h.Features.Get<TenantExecutionContext>() is not null
                    : c.User.HasClaim("clinic_id", clinicId.ToString()))
                .RequireRole("Admin", "Reception", "Practitioner")
    );
    o.AddPolicy(
        "Admin",
        p => p.RequireAuthenticatedUser()
            .RequireAssertion(c => tenancyEnabled
                ? c.Resource is HttpContext h && h.Features.Get<TenantExecutionContext>() is not null
                : c.User.HasClaim("clinic_id", clinicId.ToString()))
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
    o.RejectionStatusCode = 429;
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
builder.Services.ConfigureHttpJsonOptions(o =>
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter())
);
builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
builder.Services.AddScoped<IClinicApplicationService, ClinicApplication>();
builder.Services.AddScoped<ClinicApplication>(sp => (ClinicApplication)sp.GetRequiredService<IClinicApplicationService>());
builder
    .Services.AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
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
var app = builder.Build();
if (tenancyEnabled && (args.Contains("--bootstrap") || args.Contains("--initialize")))
    throw new InvalidOperationException("Use administrative provisioning in tenant mode.");
if (args.Contains("--migrate"))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>()
        .Database.MigrateAsync();
    return;
}

if (args.Contains("--bootstrap"))
{
    await Setup.BootstrapAsync(app.Services, app.Configuration, clinicId);
    return;
}

if (args.Contains("--initialize"))
{
    await Setup.BootstrapAsync(app.Services, app.Configuration, clinicId, onlyWhenEmpty: true);
    return;
}

if (args.Contains("--seed-demo"))
{
    await DemoSeeder.SeedAsync(app.Services, app.Configuration, clinicId);
    app.Logger.LogInformation("Dados de demonstração populados com sucesso para consultório e plataforma!");
    return;
}

// Automatic local first-run setup; production retains explicit provisioning.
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

app.UseForwardedHeaders();
app.UseMiddleware<ExcecoesMiddleware>();
if (!app.Environment.IsDevelopment())
    app.UseHsts();
app.UseHttpsRedirection();
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseRouting();
app.UseAuthentication();
if (tenancyEnabled)
    app.UseMiddleware<EstablishmentResolutionMiddleware>();
app.UseAuthorization();
app.UseRateLimiter();

// Explicit validation for JSON requests as well as forms, including login/logout.
app.Use(async (ctx, next) =>
    {
        if (
            ctx.Request.Path.StartsWithSegments("/api")
            && !HttpMethods.IsGet(ctx.Request.Method)
            && !HttpMethods.IsHead(ctx.Request.Method)
            && !HttpMethods.IsOptions(ctx.Request.Method)
        )
            await ctx.RequestServices.GetRequiredService<IAntiforgery>()
                .ValidateRequestAsync(ctx);
        await next();
    }
);
app.MapGet("/health/live", () => Results.Ok(new { status = "alive" }))
    .AllowAnonymous();
app.MapGet(
        "/health/ready",
        async (ApplicationDbContext db, CancellationToken ct) =>
            await db.Database.CanConnectAsync(ct)
                ? Results.Ok(new { status = "ready" })
                : Results.StatusCode(503)
    )
    .RequireAuthorization("Admin");
if (app.Environment.IsDevelopment())
    app.MapOpenApi()
        .RequireAuthorization("Admin");
app.MapControllers();

// Do not turn unknown API endpoints into HTML success responses.
app.Map("/api/{**path}", () => Results.NotFound())
    .RequireAuthorization("Clinic");
app.MapFallbackToFile("index.html");
app.Run();

public partial class Program
{
}
