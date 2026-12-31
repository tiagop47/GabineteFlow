using GabineteFlow.Admin.Domain.Exceptions;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Hosting;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Diagnostics;

namespace GabineteFlow.Admin.Api.Middleware;

public sealed class AdminExceptionHandler(
    ILogger<AdminExceptionHandler> logger,
    IPersistenceFailureClassifier failures
) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken
    )
    {
        if (httpContext.Response.HasStarted)
        {
            return false;
        }

        var persistence = failures.Classify(exception);
        var (status, detail, code) = exception switch
        {
            BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge } => (
                413,
                HttpProblems.Title(413),
                null
            ),
            AntiforgeryValidationException => (400, "Atualize a sessão e tente novamente.", null),
            AdminNotFoundException => (404, UserFacingMessage(exception, 404), "DomainRule"),
            NotFoundException => (404, HttpProblems.Title(404), null),
            AdminConflictException or ConflictException or SubscriptionLimitExceededException => (
                409,
                UserFacingMessage(exception, 409),
                "DomainRule"
            ),
            StaleVersionException => (412, HttpProblems.Title(412), null),
            UnauthorizedAccessException => (403, HttpProblems.Title(403), null),
            AdminDomainException or DomainException => (400, UserFacingMessage(exception, 400), "DomainRule"),
            BadHttpRequestException => (400, HttpProblems.Title(400), null),
            _ when persistence == PersistenceFailure.Transient => (
                503,
                "O sistema está momentaneamente ocupado. Tente novamente dentro de instantes.",
                "PersistenceUnavailable"
            ),
            _ when persistence == PersistenceFailure.Concurrency => (
                409,
                "O registo foi alterado concorrentemente. Atualize e tente novamente.",
                null
            ),
            _ when persistence == PersistenceFailure.Constraint => (
                409,
                "A operação colide com um registo existente ou restrição de dados.",
                null
            ),
            _ => (500, "Ocorreu um erro interno inesperado no processamento da operação.", null),
        };

        if (status >= 500)
        {
            var endpoint =
                httpContext.Features.Get<IExceptionHandlerFeature>()?.Endpoint ?? httpContext.GetEndpoint();
            await RequestErrorDiagnostics.RecordAsync(
                httpContext,
                exception,
                status,
                logger,
                endpoint as RouteEndpoint
            );
        }
        else if (status == 400)
        {
            if (logger.IsEnabled(LogLevel.Warning))
            {
                logger.LogWarning(
                    "Admin request {StatusCode} errorType={ErrorType} traceId={TraceId}",
                    status,
                    exception.GetType().Name,
                    httpContext.TraceIdentifier
                );
            }
        }
        else if (logger.IsEnabled(LogLevel.Information))
        {
            logger.LogInformation(
                "Admin request {StatusCode} errorType={ErrorType} traceId={TraceId}",
                status,
                exception.GetType().Name,
                httpContext.TraceIdentifier
            );
        }

        if (status == 503)
        {
            httpContext.Response.Headers.RetryAfter = "1";
        }

        await HttpProblems.WriteAsync(httpContext, status, detail, detail, code);
        return true;
    }

    private static string UserFacingMessage(Exception exception, int status)
    {
        return string.IsNullOrWhiteSpace(exception.Message) ? HttpProblems.Title(status) : exception.Message;
    }
}
