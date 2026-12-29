using System.Net;
using GabineteFlow.Application.Abstractions;

namespace GabineteFlow.Api.Middleware;

/// <summary>Container-local probe; handled before HTTPS, authentication and tenant selection.</summary>
public static class InternalReadiness
{
    public const string Path = "/health/internal-ready";

    public static IApplicationBuilder UseInternalReadiness(this IApplicationBuilder app)
    {
        return app.Use(
            async (http, next) =>
            {
                if (!http.Request.Path.Equals(Path, StringComparison.OrdinalIgnoreCase))
                {
                    await next();
                    return;
                }

                http.Response.Headers.CacheControl = "no-store";
                // Check the actual peer before forwarded headers can replace it with an asserted address.
                if (
                    http.Connection.RemoteIpAddress is not { } peer
                    || !IPAddress.IsLoopback(peer)
                    || !HttpMethods.IsGet(http.Request.Method)
                )
                {
                    http.Response.StatusCode = 404;
                    return;
                }

                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
                    timeout.CancelAfter(TimeSpan.FromSeconds(3));
                    var database = http.RequestServices.GetRequiredService<IDatabaseReadiness>();
                    http.Response.StatusCode = await database.CanConnectAsync(timeout.Token) ? 200 : 503;
                }
                catch (Exception) when (!http.RequestAborted.IsCancellationRequested)
                {
                    http.Response.StatusCode = 503;
                }
            }
        );
    }
}
