using GabineteFlow.Admin.Api.Middleware;
using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Exceptions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;

namespace GabineteFlow.Admin.Tests.Services;

public sealed class AdminLoggingSecurityTests
{
    private const string Payload =
        "patient@example.invalid +351912345678 NIF=123456789 Password=private-secret";

    [Theory]
    [InlineData(400)]
    [InlineData(403)]
    [InlineData(409)]
    [InlineData(500)]
    public async Task Admin_request_logs_do_not_attach_raw_exceptions_or_messages(int status)
    {
        var logger = new Mock<ILogger<AdminExceptionHandler>>();
        using var provider = new ServiceCollection()
            .AddSingleton(new Mock<IPlatformErrorService>().Object)
            .BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = provider };
        context.Response.Body = new MemoryStream();
        Exception failure = status switch
        {
            400 => new AdminDomainException(Payload),
            403 => new UnauthorizedAccessException(Payload),
            409 => new AdminConflictException(Payload),
            _ => new InvalidOperationException(Payload, new Exception(Payload)),
        };
        failure.Data["payload"] = Payload;
        await new AdminExceptionHandler(logger.Object).TryHandleAsync(context, failure, default);
        Assert.Equal(status, context.Response.StatusCode);
        AssertSafeLogs(logger);
    }

    [Fact]
    public async Task Failure_to_store_a_diagnostic_never_logs_either_exception_payload()
    {
        var factory = new Mock<IServiceScopeFactory>();
        factory.Setup(x => x.CreateScope()).Throws(new InvalidOperationException(Payload));
        var logger = new Mock<ILogger<PlatformErrorService>>();
        await new PlatformErrorService(factory.Object, logger.Object).RecordErrorAsync(
            Payload,
            "TestException",
            null,
            "/test",
            "POST"
        );
        AssertSafeLogs(logger);
    }

    private static void AssertSafeLogs<T>(Mock<ILogger<T>> logger)
    {
        var entries = logger.Invocations.Where(x => x.Method.Name == "Log").ToArray();
        Assert.NotEmpty(entries);
        Assert.All(
            entries,
            entry =>
            {
                Assert.Null(entry.Arguments[3]);
                var state = entry.Arguments[2].ToString()!;
                Assert.DoesNotContain("patient@example.invalid", state);
                Assert.DoesNotContain("912345678", state);
                Assert.DoesNotContain("123456789", state);
                Assert.DoesNotContain("private-secret", state);
            }
        );
    }
}
