using GabineteFlow.Admin.Domain.Exceptions;
using GabineteFlow.Domain.Exceptions;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;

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
                DomainException or AdminDomainException or BadHttpRequestException or AntiforgeryValidationException => 400,
                NotFoundException or AdminNotFoundException => 404,
                ConflictException or AdminConflictException or SubscriptionLimitExceededException or DbUpdateConcurrencyException or DbUpdateException => 409,
                StaleVersionException => 412,
                UnauthorizedAccessException => 403,
                XdUnavailableException or XdNotConfiguredException => 503,
                _ => 500,
            };

            if (status == 500)
                logger.LogError(
                    ex,
                    "Request failed type={ErrorType} traceId={TraceId}: {ErrorMessage}",
                    ex.GetType().Name,
                    ctx.TraceIdentifier,
                    ex.Message
                );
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

            var title = status switch
            {
                500 => "Não foi possível concluir o pedido.",
                400 when ex is not (DomainException or AdminDomainException) => "Pedido inválido.",
                409 when ex is DbUpdateConcurrencyException => "O registo foi alterado concorrentemente. Atualize e tente novamente.",
                409 when ex is DbUpdateException => "A operação colide com um registo existente ou restrição de dados.",
                _ => ex.Message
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
