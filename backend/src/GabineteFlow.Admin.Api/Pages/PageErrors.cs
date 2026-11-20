using GabineteFlow.Admin.Core.Safety;

namespace GabineteFlow.Admin.Api.Pages;

internal static class PageErrors
{
    public static string Report(HttpContext context, Exception exception, string message)
    {
        var diagnostic = PlatformErrorSanitizer.Describe(exception);
        context
            .RequestServices.GetRequiredService<ILoggerFactory>()
            .CreateLogger(typeof(PageErrors))
            .LogWarning(
                "Admin form failed type={ErrorType} code={ErrorCode} traceId={TraceId}",
                diagnostic.Types,
                diagnostic.Code,
                context.TraceIdentifier
            );
        return $"{message} Referência {context.TraceIdentifier}.";
    }
}
