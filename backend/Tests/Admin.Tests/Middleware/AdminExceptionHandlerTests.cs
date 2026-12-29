using System.IO;
using System.Security.Claims;
using System.Text.Json;
using GabineteFlow.Admin.Api.Middleware;
using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Hosting;
using GabineteFlow.Admin.Domain.Exceptions;
using GabineteFlow.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;

namespace GabineteFlow.Admin.Tests.Middleware;

public sealed class AdminExceptionHandlerTests
{
    private readonly Mock<IPlatformErrorService> errorService = new();
    private readonly AdminExceptionHandler handler;

    public AdminExceptionHandlerTests()
    {
        handler = new AdminExceptionHandler(
            NullLogger<AdminExceptionHandler>.Instance,
            new PersistenceFailureClassifier()
        );
    }

    [Theory]
    [InlineData(typeof(AdminNotFoundException), StatusCodes.Status404NotFound)]
    [InlineData(typeof(AdminConflictException), StatusCodes.Status409Conflict)]
    [InlineData(typeof(SubscriptionLimitExceededException), StatusCodes.Status409Conflict)]
    [InlineData(typeof(AdminDomainException), StatusCodes.Status400BadRequest)]
    [InlineData(typeof(InvalidOperationException), StatusCodes.Status500InternalServerError)]
    public async Task Handler_maps_known_exceptions_to_correct_status_codes(
        Type exceptionType,
        int expectedStatus
    )
    {
        using var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IRequestErrorRecorder>(errorService.Object)
            .BuildServiceProvider();
        var context = new DefaultHttpContext();
        context.RequestServices = services;
        context.Response.Body = new MemoryStream();

        Exception ex = exceptionType switch
        {
            _ when exceptionType == typeof(AdminNotFoundException) => new AdminNotFoundException(
                "Item não encontrado"
            ),
            _ when exceptionType == typeof(AdminConflictException) => new AdminConflictException("Conflito"),
            _ when exceptionType == typeof(SubscriptionLimitExceededException) =>
                new SubscriptionLimitExceededException("Limite"),
            _ when exceptionType == typeof(AdminDomainException) => new AdminDomainException(
                "Invariante violada"
            ),
            _ => new InvalidOperationException("Falha interna qualquer"),
        };

        var handled = await handler.TryHandleAsync(context, ex, default);

        Assert.True(handled);
        Assert.Equal(expectedStatus, context.Response.StatusCode);

        context.Response.Body.Seek(0, SeekOrigin.Begin);
        using var doc = await JsonDocument.ParseAsync(context.Response.Body);
        var root = doc.RootElement;

        Assert.Equal(expectedStatus, root.GetProperty("status").GetInt32());
        Assert.True(root.TryGetProperty("title", out _));
        Assert.True(root.TryGetProperty("detail", out _));
        Assert.True(root.TryGetProperty("traceId", out _));

        if (expectedStatus == StatusCodes.Status500InternalServerError)
        {
            Assert.Equal(
                "Ocorreu um erro interno inesperado no processamento da operação.",
                root.GetProperty("detail").GetString()
            );
        }
        else
        {
            Assert.Equal("DomainRule", root.GetProperty("code").GetString());
            Assert.Equal(ex.Message, root.GetProperty("title").GetString());
            Assert.Equal(ex.Message, root.GetProperty("detail").GetString());
        }
    }

    [Fact]
    public async Task Concurrency_exception_maps_to_409_with_safe_message()
    {
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Response.Body = new MemoryStream();

        var ex = new DbUpdateConcurrencyException("Erro interno de concorrência com nomes de tabelas");
        var handled = await handler.TryHandleAsync(context, ex, default);

        Assert.True(handled);
        Assert.Equal(StatusCodes.Status409Conflict, context.Response.StatusCode);

        context.Response.Body.Seek(0, SeekOrigin.Begin);
        using var doc = await JsonDocument.ParseAsync(context.Response.Body);
        var detail = doc.RootElement.GetProperty("detail").GetString();
        Assert.Equal("O registo foi alterado concorrentemente. Atualize e tente novamente.", detail);
    }

    [Theory]
    [InlineData(400, "bad-request")]
    [InlineData(403, "access-denied")]
    [InlineData(503, "40P01")]
    [InlineData(500, "22001")]
    public async Task Handler_keeps_diagnostics_safe_even_when_storage_fails(int expected, string kind)
    {
        const string payload = "patient@example.invalid +351912345678 palavra-passe-fictícia";
        var userId = Guid.NewGuid();
        var log = new Mock<ILogger<AdminExceptionHandler>>();
        using var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IRequestErrorRecorder>(errorService.Object)
            .BuildServiceProvider();
        var context = new DefaultHttpContext
        {
            RequestServices = services,
            Response = { Body = new MemoryStream() },
            User = new ClaimsPrincipal(
                new ClaimsIdentity([
                    new Claim(ClaimTypes.Name, payload),
                    new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
                ])
            ),
        };
        context.Request.Path = "/api/operations/patient@example.invalid";
        context.Request.QueryString = new QueryString("?private=+351912345678");
        context.Request.Headers.UserAgent = payload;
        context.Request.Method = "POST";
        context.SetEndpoint(
            new RouteEndpoint(
                _ => Task.CompletedTask,
                RoutePatternFactory.Parse("/api/operations/{id}"),
                0,
                null,
                null
            )
        );
        var failure = kind switch
        {
            "bad-request" => (Exception)new BadHttpRequestException(payload),
            "access-denied" => new UnauthorizedAccessException(
                payload,
                new InvalidOperationException(payload)
            ),
            _ => new DbUpdateException(payload, new PostgresException(payload, "ERROR", "ERROR", kind)),
        };
        if (expected >= 500)
        {
            errorService
                .Setup(x =>
                    x.RecordErrorAsync(
                        $"DbUpdateException>PostgresException SQLSTATE={kind}",
                        typeof(DbUpdateException).FullName!,
                        null,
                        "/api/operations/{id}",
                        "POST",
                        expected,
                        null,
                        userId.ToString(),
                        null,
                        null,
                        context.TraceIdentifier,
                        It.IsAny<CancellationToken>()
                    )
                )
                .ThrowsAsync(new InvalidOperationException(payload));
        }

        var handled = await new AdminExceptionHandler(
            log.Object,
            new PersistenceFailureClassifier()
        ).TryHandleAsync(context, failure, default);
        Assert.True(handled);
        errorService.VerifyAll();
        Assert.Equal(expected, context.Response.StatusCode);
        Assert.StartsWith("application/problem+json", context.Response.ContentType);
        Assert.Equal(expected == 503 ? "1" : "", context.Response.Headers.RetryAfter.ToString());
        context.Response.Body.Position = 0;
        using var doc = await JsonDocument.ParseAsync(context.Response.Body);
        Assert.Equal(context.TraceIdentifier, doc.RootElement.GetProperty("traceId").GetString());
        Assert.Equal(context.TraceIdentifier, context.Response.Headers["X-Correlation-Id"].ToString());
        Assert.DoesNotContain("patient@example.invalid", doc.RootElement.GetRawText());
        Assert.DoesNotContain("912345678", doc.RootElement.GetRawText());
        Assert.All(
            log.Invocations.Where(entry => entry.Method.Name == "Log"),
            entry =>
            {
                Assert.Null(entry.Arguments[3]);
                Assert.DoesNotContain("patient@example.invalid", entry.Arguments[2].ToString());
                Assert.DoesNotContain("912345678", entry.Arguments[2].ToString());
            }
        );
    }
}
