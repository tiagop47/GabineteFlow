using System.Text.Json;
using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Hosting;
using GabineteFlow.Admin.Domain.Exceptions;
using GabineteFlow.Api.Middleware;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Hosting;
using GabineteFlow.Scheduling.SmartScheduling;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;

namespace GabineteFlow.Application.Tests.Unitarios;

// A transient database failure must never look like a scheduling conflict to the user, and an unexpected
// write error must stay visible as a server error instead of hiding behind 409.
public sealed class ExceptionMiddlewareTests
{
    [Fact]
    public async Task Antiforgery_failure_returns_a_recoverable_problem_without_exception_details()
    {
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Path = "/api/test";
        context.Response.Body = new MemoryStream();
        var logger = new CapturingLogger();
        const string detail = "synthetic-csrf-detail";

        await new ExceptionMiddleware(
            _ => throw new AntiforgeryValidationException(detail),
            logger,
            new PersistenceFailureClassifier()
        ).InvokeAsync(context);

        Assert.Equal(StatusCodes.Status400BadRequest, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        using var response = await JsonDocument.ParseAsync(context.Response.Body);
        Assert.Equal("CsrfInvalid", response.RootElement.GetProperty("code").GetString());
        Assert.Equal(
            "A sessão de segurança expirou. Tente novamente.",
            response.RootElement.GetProperty("title").GetString()
        );
        Assert.DoesNotContain(detail, response.RootElement.GetRawText());
        var warning = Assert.Single(logger.Entries);
        Assert.Null(warning.Exception);
        Assert.DoesNotContain(detail, warning.Message);
    }

    [Theory]
    [InlineData(false, 500)]
    [InlineData(true, 503)]
    public async Task Persisted_diagnostics_omit_free_text_but_keep_types_sqlstate_stack_and_trace(
        bool transient,
        int status
    )
    {
        const string personal = "Paciente Fictício Aurora: diagnóstico clínico sintético";
        var recorder = new Mock<IPlatformErrorService>(MockBehavior.Strict);
        string? diagnostic = null;
        string? recordedStack = null;
        string? recordedType = null;
        recorder
            .Setup(x =>
                x.RecordErrorAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string?>(),
                    "/api/patients/{id}",
                    "POST",
                    status,
                    null,
                    null,
                    null,
                    null,
                    "synthetic-trace",
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<
                string,
                string,
                string?,
                string,
                string,
                int,
                Guid?,
                string?,
                string?,
                string?,
                string?,
                CancellationToken
            >(
                (message, type, stack, path, method, code, org, user, ip, agent, trace, ct) =>
                {
                    diagnostic = message;
                    recordedStack = stack;
                    recordedType = type;
                }
            )
            .Returns(Task.CompletedTask);
        var context = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection()
                .AddLogging()
                .AddSingleton<IRequestErrorRecorder>(recorder.Object)
                .BuildServiceProvider(),
            TraceIdentifier = "synthetic-trace",
        };
        context.Request.Path = "/api/patients/patient@example.invalid";
        context.Request.QueryString = new QueryString("?input=+351912345678");
        context.SetEndpoint(
            new RouteEndpoint(
                _ => Task.CompletedTask,
                RoutePatternFactory.Parse("/api/patients/{id}"),
                0,
                null,
                null
            )
        );
        context.Request.Method = "POST";
        context.Response.Body = new MemoryStream();
        await new ExceptionMiddleware(
            _ => ThrowSynthetic(),
            NullLogger<ExceptionMiddleware>.Instance,
            new PersistenceFailureClassifier()
        ).InvokeAsync(context);
        recorder.VerifyAll();
        Assert.Equal(status, context.Response.StatusCode);
        Assert.DoesNotContain(personal, diagnostic ?? "");
        Assert.DoesNotContain(personal, recordedStack ?? "");
        Assert.Contains(nameof(ThrowSynthetic), recordedStack);
        Assert.Equal(typeof(InvalidOperationException).FullName, recordedType);
        Assert.Equal(
            "InvalidOperationException>PostgresException SQLSTATE=" + (transient ? "40P01" : "22001"),
            diagnostic
        );

        Task ThrowSynthetic()
        {
            throw new InvalidOperationException(
                personal,
                new PostgresException(personal, "ERROR", "ERROR", transient ? "40P01" : "22001")
            );
        }
    }

    [Theory]
    [InlineData(400)]
    [InlineData(403)]
    [InlineData(409)]
    [InlineData(500)]
    [InlineData(503)]
    public async Task Logs_never_include_exception_objects_messages_inner_exceptions_or_data(int status)
    {
        const string secret =
            "email=patient@example.invalid phone=+351912345678 NIF=123456789 Password=private-secret";
        Exception failure = status switch
        {
            400 => new BadHttpRequestException(secret),
            403 => new UnauthorizedAccessException(secret),
            409 => new DbUpdateException(secret, new PostgresException(secret, "ERROR", "ERROR", "23505")),
            503 => new PostgresException(secret, "ERROR", "ERROR", "40P01"),
            _ => new InvalidOperationException(secret, new Exception(secret)),
        };
        failure.Data["payload"] = secret;
        var logger = new CapturingLogger();
        var context = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider(),
        };
        context.Request.Path = "/api/test";
        context.Response.Body = new MemoryStream();
        await new ExceptionMiddleware(
            _ => throw failure,
            logger,
            new PersistenceFailureClassifier()
        ).InvokeAsync(context);
        Assert.Equal(status, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(context.Response.Body);
        Assert.DoesNotContain(secret, body.RootElement.GetRawText());
        Assert.Equal(context.TraceIdentifier, body.RootElement.GetProperty("traceId").GetString());
        Assert.Equal(context.TraceIdentifier, context.Response.Headers["X-Correlation-Id"].ToString());
        Assert.NotEmpty(logger.Entries);
        Assert.All(
            logger.Entries,
            entry =>
            {
                Assert.Null(entry.Exception);
                Assert.DoesNotContain("patient@example.invalid", entry.Message);
                Assert.DoesNotContain("912345678", entry.Message);
                Assert.DoesNotContain("123456789", entry.Message);
                Assert.DoesNotContain("private-secret", entry.Message);
            }
        );
    }

    private sealed class CapturingLogger : ILogger<ExceptionMiddleware>
    {
        public List<(Exception? Exception, string Message)> Entries { get; } = [];

        public bool IsEnabled(LogLevel logLevel)
        {
            return true;
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            return null;
        }

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        )
        {
            Entries.Add((exception, formatter(state, exception)));
        }
    }

    [Theory]
    [InlineData("40P01", 503)] // deadlock detected
    [InlineData("40001", 503)] // serialization failure
    [InlineData("23P01", 409)] // exclusion constraint: overlapping booking
    [InlineData("23505", 409)] // unique violation: e.g. idempotency key
    [InlineData("22001", 500)] // string too long: a bug, not a conflict
    public async Task Database_write_failures_are_classified_by_sql_state(string sqlState, int expected)
    {
        var failure = new DbUpdateException(
            "save failed",
            new PostgresException("failure", "ERROR", "ERROR", sqlState)
        );
        var context = await Run(failure);
        Assert.Equal(expected, context.Response.StatusCode);
        Assert.Equal(expected == 503 ? "1" : "", context.Response.Headers.RetryAfter.ToString());
    }

    [Fact]
    public async Task Deadlock_while_waiting_for_a_lock_outside_save_changes_is_transient()
    {
        var context = await Run(new PostgresException("deadlock detected", "ERROR", "ERROR", "40P01"));
        Assert.Equal(503, context.Response.StatusCode);
    }

    [Theory]
    [InlineData("domain", 400, "Confirme o nome do cliente para anonimizar.")]
    [InlineData("conflict", 409, "O cliente tem marcações futuras. Cancele-as antes de anonimizar.")]
    [InlineData("admin-domain", 400, "Nome comercial inválido.")]
    [InlineData("admin-not-found", 404, "Conta não encontrada nesta organização.")]
    [InlineData("admin-conflict", 409, "Esta empresa já tem líder.")]
    [InlineData("subscription-limit", 409, "O limite contratado de contas ativas foi atingido.")]
    public async Task Domain_rule_messages_reach_the_client_in_portuguese_without_logging_text(
        string kind,
        int expectedStatus,
        string ruleMessage
    )
    {
        Exception failure = kind switch
        {
            "domain" => new DomainException(ruleMessage),
            "conflict" => new ConflictException(ruleMessage),
            "admin-domain" => new AdminDomainException(ruleMessage),
            "admin-not-found" => new AdminNotFoundException(ruleMessage),
            "admin-conflict" => new AdminConflictException(ruleMessage),
            _ => new SubscriptionLimitExceededException(ruleMessage),
        };
        var logger = new CapturingLogger();
        var context = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider(),
        };
        context.Request.Path = "/api/test";
        context.Response.Body = new MemoryStream();
        await new ExceptionMiddleware(
            _ => throw failure,
            logger,
            new PersistenceFailureClassifier()
        ).InvokeAsync(context);

        Assert.Equal(expectedStatus, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(context.Response.Body);
        Assert.Equal(ruleMessage, body.RootElement.GetProperty("title").GetString());
        Assert.Equal("DomainRule", body.RootElement.GetProperty("code").GetString());
        Assert.All(logger.Entries, entry => Assert.DoesNotContain(ruleMessage, entry.Message));
    }

    [Theory]
    [InlineData("smart-scheduling-access", 403)]
    [InlineData("unauthorized", 403)]
    [InlineData("bad-request", 400)]
    [InlineData("postgres-transient", 503)]
    [InlineData("unexpected", 500)]
    public async Task Infrastructure_and_access_errors_keep_their_status_and_never_expose_raw_messages(
        string kind,
        int expected
    )
    {
        const string rawDetail = "SQL provider secret patient@example.invalid +351912345678";
        Exception failure = kind switch
        {
            "smart-scheduling-access" => new SmartSchedulingAccessException(rawDetail),
            "unauthorized" => new UnauthorizedAccessException(rawDetail),
            "bad-request" => new BadHttpRequestException(rawDetail),
            "postgres-transient" => new PostgresException(rawDetail, "ERROR", "ERROR", "40P01"),
            _ => new InvalidOperationException(rawDetail),
        };
        var context = await Run(failure);
        Assert.Equal(expected, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(context.Response.Body);
        Assert.DoesNotContain("patient@example.invalid", body.RootElement.GetRawText());
        Assert.DoesNotContain("912345678", body.RootElement.GetRawText());
        Assert.DoesNotContain("SQL provider secret", body.RootElement.GetRawText());
    }

    [Theory]
    [InlineData("GET", "/lojas", "40P01", 503)]
    [InlineData("HEAD", "/", "40P01", 503)]
    [InlineData("GET", "/marcar/clinica/conta", "22001", 500)]
    [InlineData("GET", "/entrar", "22001", 500)]
    public async Task Page_navigations_get_the_html_status_page_never_problem_json(
        string method,
        string path,
        string sqlState,
        int expected
    )
    {
        var context = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider(),
        };
        context.Request.Method = method;
        context.Request.Path = path;
        context.Response.Body = new MemoryStream();
        await new ExceptionMiddleware(
            _ => throw new PostgresException("synthetic failure", "ERROR", "ERROR", sqlState),
            NullLogger<ExceptionMiddleware>.Instance,
            new PersistenceFailureClassifier()
        ).InvokeAsync(context);

        Assert.Equal(expected, context.Response.StatusCode);
        Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
        Assert.Equal("text/html; charset=utf-8", context.Response.ContentType);
        if (expected == 503)
        {
            Assert.Equal("1", context.Response.Headers.RetryAfter.ToString());
        }
        else
        {
            Assert.Equal("", context.Response.Headers.RetryAfter.ToString());
        }

        context.Response.Body.Position = 0;
        var html = await new StreamReader(context.Response.Body).ReadToEndAsync();
        if (method == "HEAD")
        {
            Assert.Empty(html);
        }
        else
        {
            Assert.Contains("Serviço temporariamente indisponível", html);
            Assert.Contains("Tentar novamente", html);
            Assert.Contains("lang=\"pt-PT\"", html);
        }

        Assert.DoesNotContain("synthetic failure", html);
        Assert.DoesNotContain("40P01", html);
        Assert.DoesNotContain("22001", html);
    }

    [Fact]
    public async Task Page_navigation_not_found_gets_the_html_404_page()
    {
        var context = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider(),
        };
        context.Request.Method = "GET";
        context.Request.Path = "/g/desconhecido";
        context.Response.Body = new MemoryStream();
        await new ExceptionMiddleware(
            _ => throw new NotFoundException(),
            NullLogger<ExceptionMiddleware>.Instance,
            new PersistenceFailureClassifier()
        ).InvokeAsync(context);

        Assert.Equal(404, context.Response.StatusCode);
        Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
        context.Response.Body.Position = 0;
        var html = await new StreamReader(context.Response.Body).ReadToEndAsync();
        Assert.Contains("Página não encontrada", html);
        Assert.Contains(">Voltar ao início</a>", html);
    }

    [Theory]
    [InlineData("POST", "/lojas")]
    [InlineData("GET", "/api/public/booking/x")]
    [InlineData("GET", "/health/live")]
    [InlineData("POST", "/webhooks/communications")]
    public async Task Non_navigation_requests_keep_problem_json(string method, string path)
    {
        var context = await RunOn(method, path, new InvalidOperationException("synthetic"));
        Assert.Equal(500, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(context.Response.Body);
        Assert.Equal(500, body.RootElement.GetProperty("status").GetInt32());
    }

    private static async Task<DefaultHttpContext> RunOn(string method, string path, Exception failure)
    {
        var context = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider(),
        };
        context.Request.Method = method;
        context.Request.Path = path;
        context.Response.Body = new MemoryStream();
        var middleware = new ExceptionMiddleware(
            _ => throw failure,
            NullLogger<ExceptionMiddleware>.Instance,
            new PersistenceFailureClassifier()
        );
        await middleware.InvokeAsync(context);
        return context;
    }

    private static Task<DefaultHttpContext> Run(Exception failure)
    {
        return RunOn("GET", "/api/test", failure);
    }
}
