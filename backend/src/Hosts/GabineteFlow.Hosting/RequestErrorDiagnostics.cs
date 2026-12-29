using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Hosting;

public static class RequestErrorDiagnostics
{
    public static async Task RecordAsync(
        HttpContext context,
        Exception exception,
        int status,
        ILogger logger,
        RouteEndpoint? endpoint,
        Guid? organizationId = null
    )
    {
        var diagnostic = PlatformErrorSanitizer.Describe(exception);
        var cleanStack = exception.StackTrace is { } stack
            ? PlatformErrorSanitizer.SanitizeText(stack)
            : null;
        logger.LogError(
            "Request failed type={ErrorType} code={ErrorCode} traceId={TraceId} status={StatusCode} stack={StackTrace}",
            diagnostic.Types,
            diagnostic.Code,
            context.TraceIdentifier,
            status,
            cleanStack
        );

        try
        {
            var service = context.RequestServices.GetService<IRequestErrorRecorder>();
            if (service is null)
            {
                return;
            }

            await service.RecordErrorAsync(
                diagnostic.Code is null ? diagnostic.Types : $"{diagnostic.Types} SQLSTATE={diagnostic.Code}",
                exception.GetType().FullName ?? exception.GetType().Name,
                cleanStack,
                endpoint?.RoutePattern.RawText ?? "/",
                context.Request.Method switch
                {
                    "GET" or "HEAD" or "POST" or "PUT" or "PATCH" or "DELETE" or "OPTIONS" => context
                        .Request
                        .Method,
                    _ => "OTHER",
                },
                status,
                organizationId,
                Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)
                    ? userId.ToString()
                    : null,
                null,
                null,
                context.TraceIdentifier,
                context.RequestAborted
            );
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "Request diagnostics could not be recorded type={ErrorType} traceId={TraceId}",
                PlatformErrorSanitizer.Describe(ex).Types,
                context.TraceIdentifier
            );
        }
    }
}
