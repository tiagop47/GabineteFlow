using GabineteFlow.Admin.Domain.Exceptions;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Domain.Exceptions;
using Microsoft.AspNetCore.Antiforgery;

namespace GabineteFlow.Api.Middleware;

public sealed class ExcecoesMiddleware(
    RequestDelegate next,
    ILogger<ExcecoesMiddleware> logger,
    IPersistenceFailureClassifier failures
)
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
            var persistence = failures.Classify(ex);
            var status = ex switch
            {
                // The server cut a body above the limit while it was being read (chunked requests).
                BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge } => 413,
                DomainException
                or AdminDomainException
                or BadHttpRequestException
                or AntiforgeryValidationException => 400,
                NotFoundException or AdminNotFoundException => 404,
                // Deadlocks, serialization failures and lost connections are transient: never report them as a
                // scheduling conflict. 503 + Retry-After lets the client retry and keeps them visible in logs.
                _ when (persistence == PersistenceFailure.Transient) => 503,
                ConflictException or AdminConflictException or SubscriptionLimitExceededException => 409,
                _ when persistence is PersistenceFailure.Concurrency or PersistenceFailure.Constraint => 409,
                StaleVersionException => 412,
                UnauthorizedAccessException => 403,
                XdUnavailableException or XdNotConfiguredException => 503,
                _ => 500,
            };

            if (status >= 500)
            {
                var diagnostic = GabineteFlow.Admin.Core.Safety.PlatformErrorSanitizer.Describe(ex);
                var cleanStack = GabineteFlow.Admin.Core.Safety.PlatformErrorSanitizer.SanitizeText(
                    ex.StackTrace
                );
                logger.LogError(
                    "Request failed type={ErrorType} code={ErrorCode} traceId={TraceId} status={StatusCode} stack={StackTrace}",
                    diagnostic.Types,
                    diagnostic.Code,
                    ctx.TraceIdentifier,
                    status,
                    cleanStack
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
                            message: diagnostic.Code is null
                                ? diagnostic.Types
                                : $"{diagnostic.Types} SQLSTATE={diagnostic.Code}",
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
                    "Request 400 type={ErrorType} traceId={TraceId}",
                    ex.GetType().Name,
                    ctx.TraceIdentifier
                );
            else
                logger.LogInformation(
                    "Request {StatusCode} type={ErrorType} traceId={TraceId}",
                    status,
                    ex.GetType().Name,
                    ctx.TraceIdentifier
                );

            if (status == 503 && (persistence == PersistenceFailure.Transient))
            {
                ctx.Response.Headers.RetryAfter = "1";
            }

            var title = status switch
            {
                500 => "Não foi possível concluir o pedido.",
                503 when (persistence == PersistenceFailure.Transient) =>
                    "O sistema está momentaneamente ocupado. Tente novamente dentro de instantes.",
                413 => "O pedido excede o tamanho máximo permitido.",
                400 when ex is not (DomainException or AdminDomainException) => "Pedido inválido.",
                409 when persistence == PersistenceFailure.Concurrency =>
                    "O registo foi alterado concorrentemente. Atualize e tente novamente.",
                409 when persistence == PersistenceFailure.Constraint =>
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
}
