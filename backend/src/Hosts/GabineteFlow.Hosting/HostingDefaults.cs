using System.Data.Common;
using System.Net;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Hosting;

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
            {
                return;
            }

            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.ForwardLimit = 1;
            options.KnownProxies.Clear();
            options.KnownIPNetworks.Clear();
            foreach (var proxy in proxies)
            {
                options.KnownProxies.Add(IPAddress.Parse(proxy));
            }
        });
    }

    /// <summary>
    ///     Local Postgres connection string for Development only: POSTGRES_PASSWORD from the repository .env (the
    ///     file compose.yaml creates the container from), then the environment, with the documented local default
    ///     as last resort. The .env wins so an unrelated machine-wide POSTGRES_PASSWORD cannot shadow it.
    /// </summary>
    public static string LocalDevelopmentConnectionString(string contentRootPath)
    {
        var password = LocalDevelopmentSetting(contentRootPath, "POSTGRES_PASSWORD");
        var builder = new DbConnectionStringBuilder
        {
            ["Host"] = "localhost",
            ["Port"] = "55432",
            ["Database"] = "gabineteflow",
            ["Username"] = "gabineteflow",
            ["Password"] = string.IsNullOrWhiteSpace(password) ? "password123" : password,
        };
        return builder.ConnectionString;
    }

    /// <summary>
    ///     A Development-only setting: the value in the repository .env (found next to compose.yaml), then the
    ///     environment variable of the same name. Null when neither is set.
    /// </summary>
    public static string? LocalDevelopmentSetting(string contentRootPath, string key)
    {
        var root = new DirectoryInfo(contentRootPath);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "compose.yaml")))
        {
            root = root.Parent;
        }

        var envFile = root is null ? null : Path.Combine(root.FullName, ".env");
        string? value = null;
        if (envFile is not null && File.Exists(envFile))
        {
            value = File.ReadLines(envFile)
                .Select(line => line.Trim())
                .FirstOrDefault(line => line.StartsWith(key + "=", StringComparison.Ordinal))
                ?[(key.Length + 1)..]?.Trim()
                .Trim('"', '\'');
        }

        if (string.IsNullOrWhiteSpace(value))
        {
            value = Environment.GetEnvironmentVariable(key);
        }

        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    /// <summary>Fixed-window policy partitioned by the key the caller derives from the request.</summary>
    public static RateLimiterOptions AddFixedWindowPolicy(
        this RateLimiterOptions options,
        string name,
        int permitLimit,
        TimeSpan window,
        Func<HttpContext, string>? partitionKey = null
    )
    {
        return options.AddPolicy(
            name,
            context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    (partitionKey ?? ClientAddress)(context),
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = permitLimit,
                        Window = window,
                        QueueLimit = 0,
                    }
                )
        );
    }

    public static string ClientAddress(HttpContext context)
    {
        return context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    }
}
