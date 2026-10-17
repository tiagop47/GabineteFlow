using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Domain.Exceptions;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Application.Abstractions;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using GabineteFlow.Admin.Api.Middleware;
using GabineteFlow.Admin.Api.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography.X509Certificates;
using System.Threading.RateLimiting;

if (args.Contains("--hash-admin-password"))
{
    Environment.ExitCode = PlatformOwnerCredentials.WritePasswordHash();
    return;
}

var builder = WebApplication.CreateBuilder(args);

// Database configuration
var connectionString = builder.Configuration.GetConnectionString("Admin")
    ?? builder.Configuration.GetConnectionString("DefaultConnection")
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
            ?["POSTGRES_PASSWORD=".Length..]
            ?.Trim()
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
    throw new InvalidOperationException("Configure a connection string 'Admin', 'DefaultConnection' ou 'Postgres:ConnectionString' para a administração central.");
}

// Fallback only permitted in local development if nothing configured
connectionString ??= "Host=localhost;Port=55432;Database=gabineteflow;Username=gabineteflow;Password=password123";

builder.Services.AddDbContext<AdminDbContext>(options =>
{
    options.UseNpgsql(connectionString);
    options.ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning));
});

// Domain & Application Services
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<IAdminRepository, AdminRepository>();
builder.Services.AddScoped<AdminApplicationService>();
builder.Services.AddScoped<ITenantEntitlementService, TenantEntitlementService>();

builder.Services.AddControllers();
builder.Services.AddRazorPages(options =>
{
    options.Conventions.AllowAnonymousToPage("/Login");
});
builder.Services.AddProblemDetails();
builder.Services.AddSingleton<PlatformOwnerCredentials>();
if (!builder.Environment.IsDevelopment() && !new PlatformOwnerCredentials(builder.Configuration).Configured)
    throw new InvalidOperationException("Configure PlatformOwner:Username e PlatformOwner:PasswordHash.");
var protection = builder.Services.AddDataProtection()
    .SetApplicationName("GabineteFlow.Admin")
    .PersistKeysToFileSystem(new DirectoryInfo(builder.Configuration["DataProtection:Path"]
        ?? Path.Combine(builder.Environment.ContentRootPath, "keys")));
var certificatePath = builder.Configuration["DataProtection:CertificatePath"];
if (!string.IsNullOrWhiteSpace(certificatePath))
    protection.ProtectKeysWithCertificate(X509CertificateLoader.LoadPkcs12FromFile(certificatePath,
        builder.Configuration["DataProtection:CertificatePassword"], X509KeyStorageFlags.EphemeralKeySet));
else if (!builder.Environment.IsDevelopment())
    throw new InvalidOperationException("Configure DataProtection:CertificatePath para proteger as chaves administrativas.");

builder.Services.AddAuthentication(PlatformOwnerCredentials.Scheme)
    .AddCookie(PlatformOwnerCredentials.Scheme, options =>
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
            var credentials = ctx.HttpContext.RequestServices.GetRequiredService<PlatformOwnerCredentials>();
            if (!credentials.Configured || ctx.Principal?.FindFirstValue("owner_stamp") != credentials.Stamp
                || ctx.Principal.FindFirstValue(ClaimTypes.NameIdentifier) != PlatformOwnerCredentials.OwnerId)
            {
                ctx.RejectPrincipal();
                await ctx.HttpContext.SignOutAsync(PlatformOwnerCredentials.Scheme);
            }
        };
    });
builder.Services.AddAuthorization(options =>
{
    var policy = new AuthorizationPolicyBuilder(PlatformOwnerCredentials.Scheme)
        .RequireAuthenticatedUser().RequireRole(PlatformOwnerCredentials.Scheme)
        .RequireClaim(ClaimTypes.NameIdentifier, PlatformOwnerCredentials.OwnerId).Build();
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
    options.AddPolicy("admin-login", http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new()
        { PermitLimit = 5, Window = TimeSpan.FromMinutes(5), QueueLimit = 0 }));
});
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    var proxies = builder.Configuration.GetSection("Proxy:KnownProxies").Get<string[]>() ?? [];
    if (proxies.Length == 0) return;
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.ForwardLimit = 1;
    options.KnownProxies.Clear();
    options.KnownIPNetworks.Clear();
    foreach (var proxy in proxies) options.KnownProxies.Add(IPAddress.Parse(proxy));
});

builder.Services.AddExceptionHandler<AdminExceptionHandler>();
builder.Services.AddProblemDetails();

var app = builder.Build();

app.UseExceptionHandler();

app.UseForwardedHeaders();
if (!app.Environment.IsDevelopment()) app.UseHsts();
app.UseHttpsRedirection();
app.UseStaticFiles();
app.Use(async (http, next) =>
{
    http.Response.Headers.CacheControl = "no-store";
    http.Response.Headers["X-Content-Type-Options"] = "nosniff";
    await next();
});
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.Use(async (http, next) =>
{
    if (http.Request.Path.StartsWithSegments("/admin/api")
        && !HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method)
        && !HttpMethods.IsOptions(http.Request.Method))
        await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http);
    await next();
});
app.MapGet("/health/live", () => Results.Ok(new { status = "alive" })).AllowAnonymous();
app.MapGet("/", () => Results.Redirect("/admin/organizations"));
app.MapGet("/admin", () => Results.Redirect("/admin/organizations"));
app.MapControllers();
app.MapRazorPages();

if (args.Contains("--migrate") || app.Environment.IsDevelopment())
{
    await using var scope = app.Services.CreateAsyncScope();
    var adminDb = scope.ServiceProvider.GetRequiredService<AdminDbContext>();
    await adminDb.Database.MigrateAsync();
}

app.Run();

// Required for WebApplicationFactory in integration tests
public partial class AdminApiMarker { }
