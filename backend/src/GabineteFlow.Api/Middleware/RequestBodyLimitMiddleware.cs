using Microsoft.AspNetCore.Http.Features;

namespace GabineteFlow.Api.Middleware;

/// <summary>One ceiling for every request body, enforced before authentication, CSRF or model binding read it.
/// The largest legitimate request (a sale with many lines, a clinical record) is a few kilobytes; the server
/// default would accept about 30 MB. A declared length above the limit is refused at once; a body without a
/// declared length (chunked) is cut by the server while it is read. Endpoints may lower the limit with
/// <c>[RequestSizeLimit]</c>, never raise it without a decision recorded in the API contract.</summary>
public sealed class RequestBodyLimitMiddleware(RequestDelegate next)
{
    public const long MaxBytes = 256 * 1024;

    public async Task InvokeAsync(HttpContext ctx)
    {
        if (ctx.Request.ContentLength > MaxBytes)
        {
            // Nothing was read: tell the client to close instead of streaming the rest.
            ctx.Response.Headers.Connection = "close";
            await Results
                .Problem(
                    statusCode: StatusCodes.Status413PayloadTooLarge,
                    title: "O pedido excede o tamanho máximo permitido.",
                    extensions: new Dictionary<string, object?> { ["traceId"] = ctx.TraceIdentifier }
                )
                .ExecuteAsync(ctx);
            return;
        }
        if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = MaxBytes;
        await next(ctx);
    }
}
