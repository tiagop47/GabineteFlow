using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Domain.Exceptions;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Admin.Api.Middleware;

public sealed class AdminExceptionHandler(ILogger<AdminExceptionHandler> logger) : IExceptionHandler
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

        var isTransient = IsTransientPostgres(exception);
        var (statusCode, title) = exception switch
        {
            _ when isTransient => (
                StatusCodes.Status503ServiceUnavailable,
                "Serviço temporariamente ocupado"
            ),
            AdminNotFoundException => (StatusCodes.Status404NotFound, "Recurso não encontrado"),
            AdminConflictException => (StatusCodes.Status409Conflict, "Conflito de integridade"),
            SubscriptionLimitExceededException => (
                StatusCodes.Status409Conflict,
                "Limite de subscrição excedido"
            ),
            DbUpdateConcurrencyException => (StatusCodes.Status409Conflict, "Conflito de concorrência"),
            DbUpdateException => (StatusCodes.Status409Conflict, "Violação de integridade de dados"),
            AdminDomainException => (StatusCodes.Status400BadRequest, "Regra de negócio inválida"),
            BadHttpRequestException => (StatusCodes.Status400BadRequest, "Pedido inválido"),
            AntiforgeryValidationException => (
                StatusCodes.Status400BadRequest,
                "Token de segurança inválido"
            ),
            UnauthorizedAccessException => (StatusCodes.Status403Forbidden, "Acesso não autorizado"),
            _ => (StatusCodes.Status500InternalServerError, "Erro interno do servidor"),
        };

        var traceId = httpContext.TraceIdentifier;

        if (statusCode == StatusCodes.Status500InternalServerError)
        {
            var cleanStack = GabineteFlow.Admin.Core.Safety.PlatformErrorSanitizer.SanitizeText(
                exception.StackTrace
            );
            logger.LogError(
                "Admin request 500 errorType={ErrorType} traceId={TraceId} stack={StackTrace}",
                exception.GetType().Name,
                traceId,
                cleanStack
            );

            var errorService = httpContext.RequestServices.GetRequiredService<IPlatformErrorService>();
            var requestPath = httpContext.Request.QueryString.HasValue
                ? $"{httpContext.Request.Path.Value}{httpContext.Request.QueryString.Value}"
                : (httpContext.Request.Path.Value ?? "/");

            await errorService.RecordErrorAsync(
                message: exception.Message,
                exceptionType: exception.GetType().FullName ?? exception.GetType().Name,
                stackTrace: exception.StackTrace,
                path: requestPath,
                httpMethod: httpContext.Request.Method,
                statusCode: statusCode,
                organizationId: null,
                userId: httpContext.User.Identity?.Name,
                ipAddress: httpContext.Connection.RemoteIpAddress?.ToString(),
                userAgent: httpContext.Request.Headers.UserAgent.ToString(),
                traceId: traceId,
                ct: cancellationToken
            );
        }
        else if (statusCode == StatusCodes.Status400BadRequest)
        {
            logger.LogWarning(
                "Admin request 400 errorType={ErrorType} traceId={TraceId}",
                exception.GetType().Name,
                traceId
            );
        }
        else
        {
            logger.LogInformation(
                "Admin request {StatusCode} errorType={ErrorType} traceId={TraceId}",
                statusCode,
                exception.GetType().Name,
                traceId
            );
        }

        var detail = statusCode switch
        {
            StatusCodes.Status503ServiceUnavailable when isTransient =>
                "O sistema está momentaneamente ocupado. Tente novamente dentro de instantes.",
            StatusCodes.Status500InternalServerError =>
                "Ocorreu um erro interno inesperado no processamento da operação.",
            StatusCodes.Status400BadRequest when exception is AntiforgeryValidationException =>
                "Atualize a sessão e tente novamente.",
            StatusCodes.Status409Conflict when exception is DbUpdateConcurrencyException =>
                "O registo foi alterado concorrentemente. Atualize e tente novamente.",
            StatusCodes.Status409Conflict when exception is DbUpdateException =>
                "A operação colide com um registo existente ou restrição de dados.",
            _ => exception.Message,
        };

        if (isTransient)
            httpContext.Response.Headers.RetryAfter = "1";

        httpContext.Response.StatusCode = statusCode;
        await httpContext.Response.WriteAsJsonAsync(
            new
            {
                type = "about:blank",
                title,
                status = statusCode,
                detail,
                traceId,
            },
            cancellationToken: cancellationToken
        );

        return true;
    }

    private static bool IsTransientPostgres(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
            if (current is Npgsql.PostgresException { SqlState: "40001" or "40P01" or "55P03" })
                return true;
        return false;
    }
}
