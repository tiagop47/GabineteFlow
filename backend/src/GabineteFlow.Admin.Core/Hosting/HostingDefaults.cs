using System.Net;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace GabineteFlow.Admin.Core.Hosting;

/// <summary>Setup shared by the clinic API and the platform admin host.</summary>
public static class HostingDefaults
{
    /// <summary>Trusts X-Forwarded-* only from the proxies listed in Proxy:KnownProxies.</summary>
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

    /// <summary>
    /// Local Postgres connection string for Development only: POSTGRES_PASSWORD from the environment or the
    /// repository .env, with the documented local default as last resort.
    /// </summary>
    public static string LocalDevelopmentConnectionString(string contentRootPath)
    {
        var root = new DirectoryInfo(contentRootPath);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "compose.yaml")))
            root = root.Parent;
        var envFile = root is null ? null : Path.Combine(root.FullName, ".env");
        var password = Environment.GetEnvironmentVariable("POSTGRES_PASSWORD");
        if (string.IsNullOrWhiteSpace(password) && envFile is not null && File.Exists(envFile))
            password = File.ReadLines(envFile)
                .Select(line => line.Trim())
                .FirstOrDefault(line => line.StartsWith("POSTGRES_PASSWORD=", StringComparison.Ordinal))
                ?["POSTGRES_PASSWORD=".Length..]?.Trim()
                .Trim('"', '\'');
        return new NpgsqlConnectionStringBuilder
        {
            Host = "localhost",
            Port = 55432,
            Database = "gabineteflow",
            Username = "gabineteflow",
            Password = string.IsNullOrWhiteSpace(password) ? "password123" : password,
        }.ConnectionString;
    }

    /// <summary>Fixed-window policy partitioned by the key the caller derives from the request.</summary>
    public static RateLimiterOptions AddFixedWindowPolicy(
        this RateLimiterOptions options,
        string name,
        int permitLimit,
        TimeSpan window,
        Func<HttpContext, string>? partitionKey = null
    ) =>
        options.AddPolicy(
            name,
            context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    (partitionKey ?? ClientAddress)(context),
                    _ => new() { PermitLimit = permitLimit, Window = window, QueueLimit = 0 }
                )
        );

    public static string ClientAddress(HttpContext context) =>
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
}
