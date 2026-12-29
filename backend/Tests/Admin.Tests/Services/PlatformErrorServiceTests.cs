using System.IO;
using System.Text.Json;
using GabineteFlow.Admin.Api.Middleware;
using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Hosting;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;

namespace GabineteFlow.Admin.Tests.Services;

public sealed class PlatformErrorServiceTests
{
    [Fact]
    public void PlatformError_entity_sets_properties_correctly()
    {
        var orgId = Guid.NewGuid();
        var error = new PlatformError(
            "Falha de conexão com gateway de faturação",
            "System.TimeoutException",
            "at GabineteFlow.Services.InvoiceGateway.SendAsync()",
            "/api/invoices/issue",
            "POST",
            502,
            orgId,
            "admin@clinica.pt",
            "192.168.1.100",
            "Mozilla/5.0",
            "trace-xyz-123"
        );

        Assert.NotEqual(Guid.Empty, error.Id);
        Assert.True(error.CreatedAt <= DateTimeOffset.UtcNow);
        Assert.Equal("Falha de conexão com gateway de faturação", error.Message);
        Assert.Equal("System.TimeoutException", error.ExceptionType);
        Assert.Equal("at GabineteFlow.Services.InvoiceGateway.SendAsync()", error.StackTrace);
        Assert.Equal("/api/invoices/issue", error.Path);
        Assert.Equal("POST", error.HttpMethod);
        Assert.Equal(502, error.StatusCode);
        Assert.Equal(orgId, error.OrganizationId);
        Assert.Equal("admin@clinica.pt", error.UserId);
        Assert.Equal("192.168.1.100", error.IpAddress);
        Assert.Equal("Mozilla/5.0", error.UserAgent);
        Assert.Equal("trace-xyz-123", error.TraceId);
        Assert.False(error.IsResolved);
        Assert.Null(error.ResolvedAt);
        Assert.Null(error.ResolvedBy);

        // Act - Mark resolved
        error.MarkAsResolved("superadmin", "Resolvido via reinício do proxy");
        Assert.True(error.IsResolved);
        Assert.NotNull(error.ResolvedAt);
        Assert.Equal("superadmin", error.ResolvedBy);
        Assert.Equal("Resolvido via reinício do proxy", error.ResolutionNotes);

        // Act - Reopen
        error.Reopen();
        Assert.False(error.IsResolved);
        Assert.Null(error.ResolvedAt);
        Assert.Null(error.ResolvedBy);
    }

    [Fact]
    public void PlatformError_truncates_oversized_fields_gracefully()
    {
        var longMessage = new string('A', 3000);
        var longType = new string('B', 300);
        var longPath = new string('C', 600);

        var error = new PlatformError(longMessage, longType, "trace", longPath, "get");

        Assert.Equal("GET", error.HttpMethod);
        Assert.Equal(500, error.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace(error.Message));
    }

    [Fact]
    public async Task AdminExceptionHandler_records_500_to_PlatformErrorService()
    {
        var mockService = new Mock<IPlatformErrorService>();
        var handler = new AdminExceptionHandler(
            NullLogger<AdminExceptionHandler>.Instance,
            new PersistenceFailureClassifier()
        );

        var context = new DefaultHttpContext();
        using var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IRequestErrorRecorder>(mockService.Object)
            .BuildServiceProvider();
        context.RequestServices = services;
        context.Response.Body = new MemoryStream();
        context.Request.Path = "/admin/api/organizations/fictitious-user";
        context.SetEndpoint(
            new RouteEndpoint(
                _ => Task.CompletedTask,
                RoutePatternFactory.Parse("/admin/api/organizations/{id}"),
                0,
                null,
                null
            )
        );
        context.Request.Method = "POST";
        context.TraceIdentifier = "test-trace-123";

        var exception = new InvalidOperationException("Erro inesperado de base de dados.");

        var handled = await handler.TryHandleAsync(context, exception, default);

        Assert.True(handled);
        Assert.Equal(StatusCodes.Status500InternalServerError, context.Response.StatusCode);

        mockService.Verify(
            x =>
                x.RecordErrorAsync(
                    "InvalidOperationException",
                    It.Is<string>(t => t.Contains("InvalidOperationException")),
                    It.IsAny<string?>(),
                    "/admin/api/organizations/{id}",
                    It.Is<string>(m => m == "POST"),
                    It.Is<int>(s => s == 500),
                    It.IsAny<Guid?>(),
                    It.IsAny<string?>(),
                    It.IsAny<string?>(),
                    It.IsAny<string?>(),
                    It.Is<string>(tr => tr == "test-trace-123"),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [AdminPostgresFact]
    public async Task ClearResolvedAsync_deletes_only_resolved_errors_and_is_idempotent()
    {
        var server = TestPostgres.ConnectionString!;
        var database = "gabineteflow_test_err_clear_" + Guid.NewGuid().ToString("N");
        var connection = new NpgsqlConnectionStringBuilder(server)
        {
            Database = database,
            Pooling = false,
        }.ConnectionString;
        var created = false;
        try
        {
            await using (var root = new NpgsqlConnection(server))
            {
                await root.OpenAsync();
                await using var command = new NpgsqlCommand($"CREATE DATABASE \"{database}\"", root);
                await command.ExecuteNonQueryAsync();
                created = true;
            }

            await using var services = new ServiceCollection()
                .AddDbContext<AdminDbContext>(options => options.UseNpgsql(connection))
                .BuildServiceProvider();
            var unresolvedIds = new List<Guid>();
            await using (var scope = services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AdminDbContext>();
                await db.Database.MigrateAsync();
                for (var i = 0; i < 3; i++)
                {
                    var resolved = new PlatformError($"Resolvido {i}", "Exception", null, "/fixture", "GET");
                    resolved.MarkAsResolved("operator", null);
                    db.Add(resolved);
                }
                for (var i = 0; i < 2; i++)
                {
                    var open = new PlatformError($"Em aberto {i}", "Exception", null, "/fixture", "GET");
                    db.Add(open);
                    unresolvedIds.Add(open.Id);
                }
                await db.SaveChangesAsync();
            }

            var service = new PlatformErrorService(
                services.GetRequiredService<IServiceScopeFactory>(),
                NullLogger<PlatformErrorService>.Instance
            );
            Assert.Equal(3, await service.ClearResolvedAsync(default));

            await using (var scope = services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AdminDbContext>();
                var remaining = await db.PlatformErrors.AsNoTracking().Select(x => x.Id).ToListAsync();
                Assert.Equal(unresolvedIds.Order(), remaining.Order());
            }

            Assert.Equal(0, await service.ClearResolvedAsync(default));
        }
        finally
        {
            if (created && database.StartsWith("gabineteflow_test_err_clear_", StringComparison.Ordinal))
            {
                await using var root = new NpgsqlConnection(server);
                await root.OpenAsync();
                await using var command = new NpgsqlCommand(
                    $"DROP DATABASE \"{database}\" WITH (FORCE)",
                    root
                );
                await command.ExecuteNonQueryAsync();
            }
        }
    }

    [Theory]
    [InlineData(
        "Host=localhost;Database=flow;Username=postgres;Password=SuperSecret123!;Port=5432;",
        "Password=[REDACTED]"
    )]
    [InlineData("Host=localhost;Database=flow;Username=postgres;Pwd=SecretPwd;Port=5432;", "Pwd=[REDACTED]")]
    [InlineData("api-key: my-secret-api-key-123456", "api-key: [REDACTED]")]
    [InlineData("client_secret=ultra_confidential_secret_here", "client_secret=[REDACTED]")]
    [InlineData("password: PlainTextPassword999", "password: [REDACTED]")]
    public void PlatformErrorSanitizer_redacts_credentials_and_connection_strings(
        string input,
        string expectedSubstring
    )
    {
        var sanitized = PlatformErrorSanitizer.SanitizeText(input);
        Assert.Contains(expectedSubstring, sanitized);
        Assert.DoesNotContain("SuperSecret123!", sanitized);
        Assert.DoesNotContain("SecretPwd", sanitized);
        Assert.DoesNotContain("my-secret-api-key-123456", sanitized);
        Assert.DoesNotContain("ultra_confidential_secret_here", sanitized);
        Assert.DoesNotContain("PlainTextPassword999", sanitized);
    }

    [Fact]
    public void PlatformErrorSanitizer_redacts_bearer_basic_and_jwt_tokens()
    {
        var jwt =
            "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiIxMjM0NTY3ODkwIiwibmFtZSI6IkpvaG4ifQ.SflKxwRJSMeKKF2QT4fwpMeJf36POk6yJV_adQssw5c";
        var input = $"Authorization header Bearer {jwt} or Basic dXNlcjpwYXNzd29yZA== failed validation.";

        var sanitized = PlatformErrorSanitizer.SanitizeText(input);

        Assert.Contains("Bearer [REDACTED]", sanitized);
        Assert.Contains("Basic [REDACTED]", sanitized);
        Assert.DoesNotContain(jwt, sanitized);
        Assert.DoesNotContain("dXNlcjpwYXNzd29yZA==", sanitized);
    }

    [Fact]
    public void PlatformErrorSanitizer_redacts_postgres_unique_constraint_pii()
    {
        var input =
            "23505: duplicate key value violates unique constraint \"ix_patients_nif\". Key (nif)=(123456789) already exists. Also Key (email)=(paciente.segredo@clinica.pt) and Key (phone)=(912345678).";

        var sanitized = PlatformErrorSanitizer.SanitizeText(input);

        Assert.Contains("Key (nif)=([REDACTED_NIF])", sanitized);
        Assert.Contains("Key (email)=([REDACTED_EMAIL])", sanitized);
        Assert.Contains("Key (phone)=([REDACTED_PHONE])", sanitized);
        Assert.DoesNotContain("123456789", sanitized);
        Assert.DoesNotContain("paciente.segredo@clinica.pt", sanitized);
        Assert.DoesNotContain("912345678", sanitized);
    }

    [Fact]
    public void PlatformErrorSanitizer_redacts_json_payloads_with_sensitive_keys()
    {
        var json =
            "{\"username\": \"admin\", \"password\": \"my-pass-word\", \"nif\": \"999888777\", \"other\": \"safe\"}";

        var sanitized = PlatformErrorSanitizer.SanitizeText(json);

        Assert.Contains("\"password\": \"[REDACTED]\"", sanitized);
        Assert.Contains("\"nif\": \"[REDACTED]\"", sanitized);
        Assert.Contains("\"username\": \"admin\"", sanitized);
        Assert.Contains("\"other\": \"safe\"", sanitized);
        Assert.DoesNotContain("my-pass-word", sanitized);
        Assert.DoesNotContain("999888777", sanitized);
    }

    [Fact]
    public void PlatformErrorSanitizer_redacts_query_string_secrets_while_preserving_safe_params()
    {
        var path =
            "/marcar/clinica-demo?page=2&token=secret-token-xyz&filter=active&sig=crypto-signature-abc&nif=123456789";

        var sanitized = PlatformErrorSanitizer.SanitizePath(path);

        Assert.Contains("page=2", sanitized);
        Assert.Contains("filter=active", sanitized);
        Assert.Contains("token=[REDACTED]", sanitized);
        Assert.Contains("sig=[REDACTED]", sanitized);
        Assert.Contains("nif=[REDACTED]", sanitized);
        Assert.DoesNotContain("secret-token-xyz", sanitized);
        Assert.DoesNotContain("crypto-signature-abc", sanitized);
        Assert.DoesNotContain("123456789", sanitized);
    }
}
