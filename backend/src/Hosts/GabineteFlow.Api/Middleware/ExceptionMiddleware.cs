using System.Security.Claims;
using GabineteFlow.Admin.Domain.Exceptions;
using GabineteFlow.Api.Public;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Signing;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Hosting;
using GabineteFlow.Scheduling.SmartScheduling;
using Microsoft.AspNetCore.Antiforgery;

namespace GabineteFlow.Api.Middleware;

public sealed class ExceptionMiddleware(
    RequestDelegate next,
    ILogger<ExceptionMiddleware> logger,
    IPersistenceFailureClassifier failures
)
{
    public async Task InvokeAsync(HttpContext ctx)
    {
        ctx.Response.Headers.CacheControl = "no-cache, no-store";
        ctx.Response.Headers.Pragma = "no-cache";
        ctx.Response.Headers.XContentTypeOptions = "nosniff";
        try
        {
            await next(ctx);
        }
        catch (Exception ex)
            when (!ctx.Response.HasStarted
                && (ex is not OperationCanceledException || !ctx.RequestAborted.IsCancellationRequested)
            )
        {
            var persistence = failures.Classify(ex);
            var status = StatusFor(ex, persistence);

            var path = ctx.Request.Path.Value ?? "";
            var redactedPath = ConfirmationPathRedactor.Redact(path);
            using var logScope =
                redactedPath == path
                    ? null
                    : logger.BeginScope(new Dictionary<string, object> { ["RequestPath"] = redactedPath });
            await LogFailureAsync(ctx, ex, status);
            PlatformTelemetry.RecordHttpError(
                status,
                ex.GetType().Name,
                persistence == PersistenceFailure.Transient
            );

            if (status == 503 && persistence == PersistenceFailure.Transient)
            {
                ctx.Response.Headers.RetryAfter = "1";
            }

            // Browser navigations must never receive problem+json: they get the same HTML status
            // pages the public routes render, with no clinic data and no caching. Failures outside
            // the page endpoints (middleware, DI, shell reads) land here too.
            if (IsPageNavigation(ctx.Request))
            {
                await WriteStatusPageAsync(ctx, status, persistence);
                return;
            }

            var (title, code) = ProblemFor(ex, status, persistence);
            await HttpProblems.WriteAsync(ctx, status, title, code: code);
        }
    }

    // Order matters: transient persistence failures must win over the conflict mappings below.
    private static int StatusFor(Exception ex, PersistenceFailure persistence)
    {
        return ex switch
        {
            // The server cut a body above the limit while it was being read (chunked requests).
            BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge } => 413,
            NotFoundException or AdminNotFoundException => 404,
            GoneException => 410,
            SigningSessionException signing => signing.Status,
            // Deadlocks, serialization failures and lost connections are transient: never report them as a
            // scheduling conflict. 503 + Retry-After lets the client retry and keeps them visible in logs.
            _ when persistence == PersistenceFailure.Transient => 503,
            ConflictException or AdminConflictException or SubscriptionLimitExceededException => 409,
            _ when persistence is PersistenceFailure.Concurrency or PersistenceFailure.Constraint => 409,
            StaleVersionException => 412,
            DomainException
            or AdminDomainException
            or BadHttpRequestException
            or AntiforgeryValidationException => 400,
            UnauthorizedAccessException or SmartSchedulingAccessException => 403,
            XdUnavailableException or XdNotConfiguredException => 503,
            _ => 500,
        };
    }

    private async Task LogFailureAsync(HttpContext ctx, Exception ex, int status)
    {
        if (status >= 500)
        {
            Guid? organizationId =
                ctx.Items.TryGetValue("OrganizationId", out var value) && value is Guid id ? id
                : Guid.TryParse(ctx.User.FindFirstValue("org_id"), out var claimId) ? claimId
                : null;
            await RequestErrorDiagnostics.RecordAsync(
                ctx,
                ex,
                status,
                logger,
                ctx.GetEndpoint() as RouteEndpoint,
                organizationId
            );
        }
        else if (status == 400)
        {
            logger.LogWarning(
                "Request 400 type={ErrorType} traceId={TraceId}",
                ex.GetType().Name,
                ctx.TraceIdentifier
            );
        }
        else if (logger.IsEnabled(LogLevel.Information))
        {
            logger.LogInformation(
                "Request {StatusCode} type={ErrorType} traceId={TraceId}",
                status,
                ex.GetType().Name,
                ctx.TraceIdentifier
            );
        }
    }

    private static Task WriteStatusPageAsync(HttpContext ctx, int status, PersistenceFailure persistence)
    {
        var transient = persistence == PersistenceFailure.Transient;
        var (html, pageStatus) =
            status == StatusCodes.Status404NotFound
                ? (PublicPageMetadata.NotFoundPage(), StatusCodes.Status404NotFound)
                : (
                    PublicPageMetadata.UnavailablePage(),
                    transient
                        ? StatusCodes.Status503ServiceUnavailable
                        : StatusCodes.Status500InternalServerError
                );
        ctx.Response.Headers.CacheControl = "no-store";
        return PublicPageMetadata.HtmlResponse(ctx, html, pageStatus).ExecuteAsync(ctx);
    }

    private static (string Title, string? Code) ProblemFor(
        Exception ex,
        int status,
        PersistenceFailure persistence
    )
    {
        return ex switch
        {
            _ when persistence == PersistenceFailure.Transient => (
                "O sistema está momentaneamente ocupado. Tente novamente dentro de instantes.",
                "PersistenceUnavailable"
            ),
            _ when persistence == PersistenceFailure.Concurrency => (
                "O registo foi alterado concorrentemente. Atualize e tente novamente.",
                null
            ),
            _ when persistence == PersistenceFailure.Constraint => (
                "A operação colide com um registo existente ou restrição de dados.",
                null
            ),
            XdUnavailableException => ("O XD está temporariamente indisponível.", "XdUnavailable"),
            XdNotConfiguredException => ("A ligação XD ainda não está configurada.", "XdNotConfigured"),
            AntiforgeryValidationException => (
                "A sessão de segurança expirou. Tente novamente.",
                "CsrfInvalid"
            ),
            SmartSchedulingAccessException { Message: "ModuleNotLicensed" }
            or UnauthorizedAccessException { Message: "ModuleNotLicensed" } => (
                "Este módulo não está ativo neste estabelecimento.",
                "ModuleNotLicensed"
            ),
            UnauthorizedAccessException { Message: "SigningPinRoleRequired" } => (
                "Só o líder ou colaboradores com papel de administração ou receção podem ter PIN de assinatura.",
                "SigningPinRoleRequired"
            ),
            SigningSessionException signing => (
                signing.Status == 410
                    ? "O pedido de assinatura expirou."
                    : "A sessão de assinatura não é válida.",
                signing.Code
            ),
            ConflictException { Code: { } conflictCode } => (ex.Message, conflictCode),
            GoneException => (ex.Message, "LinkExpired"),
            DomainException or ConflictException or AdminDomainException => (
                string.IsNullOrWhiteSpace(ex.Message) ? HttpProblems.Title(status) : ex.Message,
                "DomainRule"
            ),
            _ => (HttpProblems.Title(status), null),
        };
    }

    private static bool IsPageNavigation(HttpRequest request)
    {
        return (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method))
            && !request.Path.StartsWithSegments("/api")
            && !request.Path.StartsWithSegments("/health")
            && !request.Path.StartsWithSegments("/webhooks");
    }
}
