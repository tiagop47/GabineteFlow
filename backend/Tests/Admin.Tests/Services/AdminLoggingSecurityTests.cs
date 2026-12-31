using System.Data.Common;
using GabineteFlow.Admin.Api.Middleware;
using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Hosting;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Exceptions;
using GabineteFlow.Communications;
using GabineteFlow.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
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
        logger.Setup(x => x.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
        using var provider = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IRequestErrorRecorder>(new Mock<IPlatformErrorService>().Object)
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
        await new AdminExceptionHandler(logger.Object, new PersistenceFailureClassifier()).TryHandleAsync(
            context,
            failure,
            default
        );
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

    // Each case leaked before: free-text contacts, msisdn without "+", XML/JSON keys outside the old list,
    // escaped quotes, numeric JSON values, URL credentials, quoted EF columns and NIFs outside [1235689].
    [Theory]
    [InlineData(
        "Contactar paciente.ficticio@example.invalid sem resposta",
        "paciente.ficticio@example.invalid"
    )]
    [InlineData("telemóvel 912 345 678 recusou", "912 345 678")]
    [InlineData("Destino +351 912 345 678 indisponível", "912 345 678")]
    [InlineData("Destino 00351912345678 indisponível", "912345678")]
    [InlineData("Fixo 221 234 567 da clínica", "221 234 567")]
    [InlineData("msisdn=351912345678&sender=Clinica", "351912345678")]
    [InlineData("<msisdn>351912345678</msisdn>", "351912345678")]
    [InlineData("<password>pw-ficticia</password>", "pw-ficticia")]
    [InlineData("<messageText>Ola Ana, consulta de psiquiatria</messageText>", "psiquiatria")]
    [InlineData("{\"patientEmail\":\"a.b@example.invalid\"}", "a.b@example.invalid")]
    [InlineData("{\"phoneNumber\":\"+44 20 7946 0958\"}", "7946 0958")]
    [InlineData("{\"to\":\"outra.pessoa@example.invalid\"}", "outra.pessoa@example.invalid")]
    [InlineData("{\"nif\":701234567,\"id\":1}", "701234567")]
    [InlineData("{\"password\":\"ab\\\"cd-segredo-ficticio\"}", "cd-segredo-ficticio")]
    [InlineData("Falha em postgres://gf:pg-ficticia@db:5432/gf", "pg-ficticia")]
    [InlineData("secret='duas palavras ficticias'", "palavras ficticias")]
    [InlineData("access_token=tok-ficticio-123", "tok-ficticio-123")]
    [InlineData(
        "Key (\"OrganizationId\", \"NormalizedEmail\")=(0f8fad5b-d9cb-469f-a165-70867728950e, PACIENTE@EXAMPLE.INVALID)",
        "PACIENTE@EXAMPLE.INVALID"
    )]
    [InlineData("Key (tax_number)=(123456789) already exists.", "123456789")]
    [InlineData("contribuinte PT 123 456 789 inválido", "123 456 789")]
    [InlineData("NIF 701234567 inválido", "701234567")]
    [InlineData("Dado inválido: 123456789", "123456789")]
    [InlineData("Host=db;Password=\"parte-um;parte-dois\";Database=gf", "parte-dois")]
    [InlineData("Host=db;Pwd='parte-um;parte-dois';Database=gf", "parte-dois")]
    public void Sanitizer_removes_contacts_nif_and_credentials_from_free_text_xml_and_json(
        string input,
        string secret
    )
    {
        var sanitized = PlatformErrorSanitizer.SanitizeText(input);

        Assert.DoesNotContain(secret, sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(string.Empty, sanitized);
    }

    [Fact]
    public void Sanitizer_redacts_the_shared_payload_with_typed_markers()
    {
        var sanitized = PlatformErrorSanitizer.SanitizeText(Payload);

        Assert.Equal("[REDACTED_EMAIL] [REDACTED_PHONE] NIF: [REDACTED_NIF] Password=[REDACTED]", sanitized);
    }

    [Fact]
    public void Sanitizer_keeps_technical_identifiers_used_for_diagnosis_and_reconciliation()
    {
        const string input =
            "traceparent 00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01 trace 0HNA1B2C3D4E5:00000003 "
            + "message 3f2504e0-4f89-11d3-9a0c-0305e82c3301 SQLSTATE 23505 at 2026-11-06T12:00:00.1234567+00:00 "
            + "from 10.0.0.12:5432 ticks 638123456789012345 status 503 "
            + "Key (\"Id\")=(7c9e6679-7425-40de-944b-e07fc1f90ae7) already exists.";

        Assert.Equal(input, PlatformErrorSanitizer.SanitizeText(input));
    }

    [Fact]
    public void Sanitizer_redacts_contacts_in_path_segments_and_keeps_technical_parameters()
    {
        var sanitized = PlatformErrorSanitizer.SanitizePath(
            "/api/patients/by-email/paciente%40example.invalid?page=2&phone=912345678&clinicId=3f2504e0-4f89-11d3-9a0c-0305e82c3301"
        );

        Assert.DoesNotContain("paciente", sanitized);
        Assert.DoesNotContain("912345678", sanitized);
        Assert.Contains("page=2", sanitized);
        Assert.Contains("clinicId=3f2504e0-4f89-11d3-9a0c-0305e82c3301", sanitized);
    }

    [Fact]
    public void Sanitizer_bounds_oversized_input_without_returning_the_original()
    {
        var input = new string('a', 100_000) + " paciente@example.invalid";

        var sanitized = PlatformErrorSanitizer.SanitizeText(input);

        Assert.True(sanitized.Length <= 64 * 1024);
        Assert.DoesNotContain("paciente@example.invalid", sanitized);
    }

    [Fact]
    public void Failure_description_keeps_types_and_sqlstate_but_never_the_messages()
    {
        var failure = new DbUpdateException(Payload, new FakeDbException(Payload, "23505"));

        var (types, code) = PlatformErrorSanitizer.Describe(failure);
        var (workerTypes, workerCode) = OutboxProcessor.DescribeFailure(failure);

        Assert.Equal("DbUpdateException>FakeDbException", types);
        Assert.Equal("23505", code);
        Assert.Equal(types, workerTypes);
        Assert.Equal(code, workerCode);
        Assert.Null(PlatformErrorSanitizer.Describe(new FakeDbException(Payload, Payload)).Code);
    }

    [Fact]
    public async Task Outbox_cycle_failure_logs_type_and_code_without_the_exception_or_its_message()
    {
        var factory = new Mock<IServiceScopeFactory>();
        factory.Setup(x => x.CreateScope()).Throws(new FakeDbException(Payload, "08006"));
        var gate = new Mock<IDeliveryGate>();
        gate.Setup(x => x.SendingEnabled).Returns(true);
        var logger = new Mock<ILogger<OutboxProcessor>>();
        var processor = new OutboxProcessor(
            factory.Object,
            gate.Object,
            TimeProvider.System,
            new ConfigurationBuilder().Build(),
            logger.Object
        );

        await processor.StartAsync(default);
        // ExecuteAsync may run on a background thread: wait for the first cycle, then stop before the next.
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!logger.Invocations.Any(x => x.Method.Name == "Log") && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }

        await processor.StopAsync(default);

        AssertSafeLogs(logger);
        var state = logger.Invocations.First(x => x.Method.Name == "Log").Arguments[2].ToString()!;
        Assert.Contains("FakeDbException", state);
        Assert.Contains("08006", state);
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

    private sealed class FakeDbException(string message, string state) : DbException(message)
    {
        public override string? SqlState => state;
    }
}
