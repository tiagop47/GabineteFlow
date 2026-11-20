using System.Security.Claims;
using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Safety;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Admin.Core.Hosting;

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
            var service = context.RequestServices.GetService<IPlatformErrorService>();
            if (service is null)
                return;

            await service.RecordErrorAsync(
                message: diagnostic.Code is null
                    ? diagnostic.Types
                    : $"{diagnostic.Types} SQLSTATE={diagnostic.Code}",
                exceptionType: exception.GetType().FullName ?? exception.GetType().Name,
                stackTrace: cleanStack,
                path: endpoint?.RoutePattern.RawText ?? "/",
                httpMethod: context.Request.Method switch
                {
                    "GET" or "HEAD" or "POST" or "PUT" or "PATCH" or "DELETE" or "OPTIONS" => context
                        .Request
                        .Method,
                    _ => "OTHER",
                },
                statusCode: status,
                organizationId: organizationId,
                userId: Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)
                    ? userId.ToString()
                    : null,
                ipAddress: null,
                userAgent: null,
                traceId: context.TraceIdentifier,
                ct: context.RequestAborted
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
