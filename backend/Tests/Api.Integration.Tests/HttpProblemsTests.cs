using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using GabineteFlow.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class HttpProblemsTests
{
    [Fact]
    public async Task Validation_errors_omit_json_paths_input_and_clr_type_names()
    {
        await using var app = await StartHostAsync();
        using var client = app.GetTestClient();
        foreach (
            var json in new[]
            {
                """{"id":"patient@example.invalid"}""",
                """{"patient@example.invalid":"+351912345678"}""",
            }
        )
        {
            using var request = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
            using var response = await client.PostAsync("/api/problem-probe", request);
            var problem = await ReadProblemAsync(response, HttpStatusCode.BadRequest);

            Assert.Equal("Os dados do pedido são inválidos.", problem.GetProperty("title").GetString());
            Assert.Equal(
                "Verifique os campos obrigatórios e o formato dos valores.",
                problem.GetProperty("errors").GetProperty("")[0].GetString()
            );
            var body = problem.GetRawText();
            Assert.DoesNotContain("System.Guid", body);
            Assert.DoesNotContain("BindingProbe", body);
            Assert.DoesNotContain("patient@example.invalid", body);
            Assert.DoesNotContain("912345678", body);
        }
    }

    [Theory]
    [InlineData("/api/problem-probe", HttpStatusCode.Forbidden)]
    [InlineData("/api/busy", HttpStatusCode.ServiceUnavailable)]
    [InlineData("/api/limited", HttpStatusCode.TooManyRequests)]
    [InlineData("/api/session-required", HttpStatusCode.Unauthorized)]
    [InlineData("/api/missing", HttpStatusCode.NotFound)]
    public async Task Mvc_minimal_and_empty_error_responses_have_the_same_reference_in_body_and_header(
        string path,
        HttpStatusCode status
    )
    {
        await using var app = await StartHostAsync();
        using var client = app.GetTestClient();
        using var response = await client.GetAsync(path);
        await ReadProblemAsync(response, status);
    }

    [Fact]
    public async Task Status_code_pages_only_rewrite_api_routes()
    {
        await using var app = await StartHostAsync();
        using var client = app.GetTestClient();

        using var staticMiss = await client.GetAsync("/missing.js");
        Assert.Equal(HttpStatusCode.NotFound, staticMiss.StatusCode);
        Assert.NotEqual("application/problem+json", staticMiss.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public void Validation_warmup_logs_a_technical_warning_and_never_blocks_startup_when_a_validator_throws()
    {
        var logs = new List<(LogLevel Level, Exception? Exception, string Message)>();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<ILoggerFactory>(new CapturingLoggerFactory(logs));
        services.AddControllers().AddApplicationPart(typeof(ThrowingWarmupProbeController).Assembly);
        using var provider = services.BuildServiceProvider();

        var prepared = MvcValidationWarmup.Run(provider);

        Assert.True(prepared > 0);
        var warnings = logs.Where(entry =>
                entry.Level == LogLevel.Warning
                && entry.Message.Contains(nameof(ThrowingWarmupProbeController.ThrowingRecord))
            )
            .ToArray();
        Assert.NotEmpty(warnings);
        Assert.All(
            warnings,
            warning =>
            {
                Assert.Null(warning.Exception);
                Assert.Contains(nameof(InvalidOperationException), warning.Message);
                Assert.DoesNotContain("sensitive-warmup-text", warning.Message);
            }
        );
    }

    private static async Task<WebApplication> StartHostAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder
            .Services.AddControllers()
            .AddApplicationPart(typeof(HttpProblemsProbeController).Assembly)
            .AddJsonOptions(options =>
                options.JsonSerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
            )
            .AddHttpProblems();
        var app = builder.Build();
        app.UseRequestCorrelation();
        app.UseWhen(
            ctx => ctx.Request.Path.StartsWithSegments("/api"),
            branch =>
                branch.UseStatusCodePages(status =>
                    HttpProblems.WriteAsync(status.HttpContext, status.HttpContext.Response.StatusCode)
                )
        );
        app.MapControllers();
        app.MapGet("/api/busy", () => Results.Problem(statusCode: 503));
        app.MapGet("/api/limited", () => Results.StatusCode(429));
        app.MapGet("/api/session-required", () => Results.Unauthorized());
        await app.StartAsync();
        return app;
    }

    private static async Task<JsonElement> ReadProblemAsync(
        HttpResponseMessage response,
        HttpStatusCode status
    )
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        Assert.Equal((int)status, root.GetProperty("status").GetInt32());
        var trace = root.GetProperty("traceId").GetString();
        Assert.False(string.IsNullOrWhiteSpace(trace));
        Assert.Equal(response.Headers.GetValues(HttpProblems.CorrelationHeader).Single(), trace);
        return root.Clone();
    }
}

[ApiController]
[Route("api/problem-probe")]
public sealed class HttpProblemsProbeController : ControllerBase
{
    public sealed record BindingProbe(Guid Id);

    [HttpPost]
    public IActionResult Bind(BindingProbe request)
    {
        return Ok(request);
    }

    [HttpGet]
    public IActionResult Deny()
    {
        return new ObjectResult(new ProblemDetails { Status = 403, Title = "Acesso recusado." })
        {
            StatusCode = 403,
        };
    }
}

[ApiController]
[Route("api/warmup-probe")]
public sealed class ThrowingWarmupProbeController : ControllerBase
{
    public sealed record ThrowingRecord(string? Name) : IValidatableObject
    {
        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
        {
            throw new InvalidOperationException("sensitive-warmup-text");
        }
    }

    [HttpPost]
    public IActionResult Submit(ThrowingRecord request)
    {
        return Ok(request);
    }
}

file sealed class CapturingLoggerFactory(List<(LogLevel Level, Exception? Exception, string Message)> logs)
    : ILoggerFactory
{
    public void AddProvider(ILoggerProvider provider) { }

    public ILogger CreateLogger(string categoryName)
    {
        return new CapturingLogger(logs);
    }

    public void Dispose() { }

    private sealed class CapturingLogger(List<(LogLevel Level, Exception? Exception, string Message)> logs)
        : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            return null;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return true;
        }

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        )
        {
            logs.Add((logLevel, exception, formatter(state, exception)));
        }
    }
}
