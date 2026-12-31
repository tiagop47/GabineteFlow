using System.Security.Cryptography;

namespace GabineteFlow.Api.Middleware;

/// <summary>Browser hardening for the SPA and API.</summary>
public static class SecurityHeaders
{
    // Exact style block in frontend/public/offline.html, which the service worker precaches.
    private const string OfflineStyle = "'sha256-DyLgAfpYtjkgIvXt3e8YL8L6M3v6OyDGCpe5Oi3dbMw='";
    private const string PolicyStart = "default-src 'self'; script-src 'self'; style-src 'self' ";
    private const string PolicyEnd =
        "; style-src-attr 'none'; img-src 'self' data:; font-src 'self'; connect-src 'self'; "
        + "frame-src https://www.google.com; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'";

    internal static string SetHtmlStyleNonce(HttpResponse response)
    {
        var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        response.Headers.ContentSecurityPolicy = PolicyStart + $"'nonce-{nonce}'" + PolicyEnd;
        response.Headers.CacheControl = "no-store";
        return nonce;
    }

    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app)
    {
        return app.Use(
            async (http, next) =>
            {
                var headers = http.Response.Headers;
                headers.ContentSecurityPolicy = PolicyStart + OfflineStyle + PolicyEnd;
                headers.XFrameOptions = "DENY";
                headers.XContentTypeOptions = "nosniff";
                headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
                headers["Permissions-Policy"] =
                    "camera=(), microphone=(), geolocation=(), payment=(), usb=()";
                headers["Cross-Origin-Opener-Policy"] = "same-origin";
                await next();
            }
        );
    }
}
