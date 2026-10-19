using GabineteFlow.Admin.Domain.Exceptions;
using GabineteFlow.Domain.Exceptions;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Api.Middleware;

public sealed class ExcecoesMiddleware(RequestDelegate next, ILogger<ExcecoesMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext ctx)
    {
        ctx.Response.Headers.CacheControl = "no-cache, no-store";
        ctx.Response.Headers.Pragma = "no-cache";
        ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
        try
        {
            await next(ctx);
        }
        catch (Exception ex) when (!ctx.Response.HasStarted && ex is not OperationCanceledException)
        {
            var status = ex switch
            {
                DomainException
                or AdminDomainException
                or BadHttpRequestException
                or AntiforgeryValidationException => 400,
                NotFoundException or AdminNotFoundException => 404,
                // Deadlocks, serialization failures and lost connections are transient: never report them as a
                // scheduling conflict. 503 + Retry-After lets the client retry and keeps them visible in logs.
                _ when IsTransient(ex) => 503,
                ConflictException
                or AdminConflictException
                or SubscriptionLimitExceededException
                or DbUpdateConcurrencyException => 409,
                DbUpdateException
                {
                    InnerException: PostgresException { SqlState: "23505" or "23P01" or "23503" or "23514" }
                } => 409,
                StaleVersionException => 412,
                UnauthorizedAccessException => 403,
                XdUnavailableException or XdNotConfiguredException => 503,
                _ => 500,
            };

            if (status >= 500)
            {
                var cleanMessage = GabineteFlow.Admin.Core.Safety.PlatformErrorSanitizer.SanitizeText(
                    ex.Message
                );
                logger.LogError(
                    ex,
                    "Request failed type={ErrorType} traceId={TraceId} status={StatusCode}: {ErrorMessage}",
                    ex.GetType().Name,
                    ctx.TraceIdentifier,
                    status,
                    cleanMessage
                );

                try
                {
                    var errorService =
                        ctx.RequestServices.GetService<GabineteFlow.Admin.Core.Abstractions.IPlatformErrorService>();
                    if (errorService is not null)
                    {
                        Guid? orgId = null;
                        if (ctx.Items.TryGetValue("OrganizationId", out var rawOrg) && rawOrg is Guid g)
                            orgId = g;
                        else if (
                            ctx.User.FindFirst("org_id")?.Value is string s
                            && Guid.TryParse(s, out var parsedG)
                        )
                            orgId = parsedG;

                        var requestPath = ctx.Request.QueryString.HasValue
                            ? $"{ctx.Request.Path.Value}{ctx.Request.QueryString.Value}"
                            : (ctx.Request.Path.Value ?? "/");

                        await errorService.RecordErrorAsync(
                            message: ex.Message,
                            exceptionType: ex.GetType().FullName ?? ex.GetType().Name,
                            stackTrace: ex.StackTrace,
                            path: requestPath,
                            httpMethod: ctx.Request.Method,
                            statusCode: status,
                            organizationId: orgId,
                            userId: ctx.User.Identity?.Name,
                            ipAddress: ctx.Connection.RemoteIpAddress?.ToString(),
                            userAgent: ctx.Request.Headers.UserAgent.ToString(),
                            traceId: ctx.TraceIdentifier
                        );
                    }
                }
                catch
                {
                    // Fail-safe: recording failure must never prevent response serialization
                }
            }
            else if (status == 400)
                logger.LogWarning(
                    ex,
                    "Request 400 type={ErrorType} traceId={TraceId}: {ErrorMessage}",
                    ex.GetType().Name,
                    ctx.TraceIdentifier,
                    ex.Message
                );
            else
                logger.LogInformation(
                    "Request {StatusCode} type={ErrorType} traceId={TraceId}: {ErrorMessage}",
                    status,
                    ex.GetType().Name,
                    ctx.TraceIdentifier,
                    ex.Message
                );

            if (status == 503 && IsTransient(ex))
            {
                ctx.Response.Headers.RetryAfter = "1";
                logger.LogWarning(ex, "Transient database failure traceId={TraceId}", ctx.TraceIdentifier);
            }

            var title = status switch
            {
                500 => "Não foi possível concluir o pedido.",
                503 when IsTransient(ex) =>
                    "O sistema está momentaneamente ocupado. Tente novamente dentro de instantes.",
                400 when ex is not (DomainException or AdminDomainException) => "Pedido inválido.",
                409 when ex is DbUpdateConcurrencyException =>
                    "O registo foi alterado concorrentemente. Atualize e tente novamente.",
                409 when ex is DbUpdateException =>
                    "A operação colide com um registo existente ou restrição de dados.",
                _ => ex.Message,
            };

            await Results
                .Problem(
                    statusCode: status,
                    title: title,
                    extensions: new Dictionary<string, object?> { ["traceId"] = ctx.TraceIdentifier }
                )
                .ExecuteAsync(ctx);
        }
    }

    private static bool IsTransient(Exception ex) =>
        (ex as DbUpdateException)?.InnerException
            is PostgresException { SqlState: "40001" or "40P01" }
                or NpgsqlException { IsTransient: true }
        || ex is PostgresException { SqlState: "40001" or "40P01" }
        || ex is NpgsqlException { IsTransient: true }
        || ex.InnerException is NpgsqlException { IsTransient: true };
}
