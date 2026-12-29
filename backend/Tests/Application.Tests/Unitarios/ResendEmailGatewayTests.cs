using System.Net;
using GabineteFlow.Communications;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using Resend;

namespace GabineteFlow.Application.Tests.Unitarios;

// The Resend gateway maps provider outcomes without ever reaching the network: the SDK client is
// injected through the clientFactory seam and the HttpClient comes from a stub factory.
public sealed class ResendEmailGatewayTests
{
    private const string ApiKey = "re_test_secret_never_logged";

    private static IConfiguration Config(params (string Key, string? Value)[] extra)
    {
        var values = new Dictionary<string, string?>
        {
            ["Resend:ApiKey"] = ApiKey,
            ["Resend:FromEmail"] = "no-reply@exemplo.pt",
        };
        foreach (var (key, value) in extra)
        {
            values[key] = value;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private static EmailSubmission Message()
    {
        return new EmailSubmission(
            Guid.NewGuid(),
            "paciente@example.invalid",
            "Ana Silva",
            "A sua consulta",
            "Lembrete: consulta amanhã às 10:00.",
            "Receção",
            Guid.NewGuid()
        );
    }

    private static Mock<IResend> ResendReturning(ResendResponse<Guid> response)
    {
        var mock = new Mock<IResend>(MockBehavior.Strict);
        mock.Setup(x =>
                x.EmailSendAsync(It.IsAny<string>(), It.IsAny<EmailMessage>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(response);
        return mock;
    }

    private static ResendEmailGateway Gateway(
        Mock<IResend> resend,
        IConfiguration config,
        ILogger<ResendEmailGateway>? logger = null
    )
    {
        return new ResendEmailGateway(
            new StubHttpClientFactory(),
            config,
            clientFactory: (_, _) => resend.Object,
            logger: logger
        );
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(" \t", null)]
    [InlineData("<p>Lembrete de consulta</p>", "<p>Lembrete de consulta</p>")]
    public async Task Send_builds_the_resend_message_with_tag_reply_to_and_idempotency_key(
        string? html,
        string? expectedHtml
    )
    {
        var id = Guid.NewGuid();
        var message = Message() with { MessageId = id, Html = html };
        EmailMessage? sent = null;
        string? idempotencyKey = null;
        var mock = new Mock<IResend>(MockBehavior.Strict);
        mock.Setup(x =>
                x.EmailSendAsync(It.IsAny<string>(), It.IsAny<EmailMessage>(), It.IsAny<CancellationToken>())
            )
            .Callback<string, EmailMessage, CancellationToken>(
                (key, email, _) =>
                {
                    idempotencyKey = key;
                    sent = email;
                }
            )
            .ReturnsAsync(new ResendResponse<Guid>(Guid.NewGuid(), null));
        var gateway = Gateway(
            mock,
            Config(("Resend:FromName", "Gabinete"), ("Resend:ReplyTo", "apoio@exemplo.pt"))
        );

        var result = await gateway.SendAsync(message, default);

        Assert.Equal(DeliveryOutcome.Accepted, result.Outcome);
        Assert.NotNull(result.MessageId);
        Assert.Equal(id.ToString("N"), idempotencyKey);
        Assert.NotNull(sent);
        Assert.Equal("no-reply@exemplo.pt", sent!.From!.Email);
        Assert.Equal("Receção", sent.From.DisplayName);
        Assert.Single(sent.To);
        Assert.Equal("paciente@example.invalid", sent.To[0].Email);
        Assert.Equal("Ana Silva", sent.To[0].DisplayName);
        Assert.Equal("A sua consulta", sent.Subject);
        Assert.Equal(message.Text, sent.TextBody);
        Assert.Equal(expectedHtml, sent.HtmlBody);
        Assert.Equal("apoio@exemplo.pt", sent.ReplyTo?[0].Email);
        var tag = Assert.Single(sent.Tags!);
        Assert.Equal("gf-message", tag.Name);
        Assert.Equal(id.ToString("N"), tag.Value);
    }

    [Fact]
    public async Task Sender_name_falls_back_to_configured_name_and_unusable_names_drop_only_the_name()
    {
        var mock = ResendReturning(new ResendResponse<Guid>(Guid.NewGuid(), null));
        EmailMessage? sent = null;
        mock.Setup(x =>
                x.EmailSendAsync(It.IsAny<string>(), It.IsAny<EmailMessage>(), It.IsAny<CancellationToken>())
            )
            .Callback<string, EmailMessage, CancellationToken>((_, email, _) => sent = email)
            .ReturnsAsync(new ResendResponse<Guid>(Guid.NewGuid(), null));
        var gateway = Gateway(mock, Config(("Resend:FromName", "GabineteFlow")));

        // Blank sender name: the configured display name applies.
        await gateway.SendAsync(Message() with { SenderName = "  " }, default);
        Assert.Equal("GabineteFlow", sent!.From!.DisplayName);

        // A name that would corrupt the header loses only the display name, never the address.
        await gateway.SendAsync(Message() with { SenderName = "Mau \"Nome\" <x>" }, default);
        Assert.Null(sent.From.DisplayName);
        Assert.Equal("no-reply@exemplo.pt", sent.From.Email);
    }

    [Fact]
    public async Task Stored_organization_account_overrides_the_platform_configuration()
    {
        ResendClientOptions? options = null;
        var mock = new Mock<IResend>(MockBehavior.Strict);
        mock.Setup(x =>
                x.EmailSendAsync(It.IsAny<string>(), It.IsAny<EmailMessage>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(new ResendResponse<Guid>(Guid.NewGuid(), null));
        var account = new EmailAccount(
            "re_org_secret",
            "clinica@organizada.pt",
            "Clínica",
            "resposta@organizada.pt",
            "https://api.resend.com",
            null
        );
        var accounts = new Mock<IEmailAccountSource>(MockBehavior.Strict);
        accounts
            .Setup(x => x.LoadAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(account);
        var gateway = new ResendEmailGateway(
            new StubHttpClientFactory(),
            Config(),
            accounts.Object,
            clientFactory: (o, _) =>
            {
                options = o;
                return mock.Object;
            }
        );

        var result = await gateway.SendAsync(Message(), default);

        Assert.Equal(DeliveryOutcome.Accepted, result.Outcome);
        accounts.Verify(x => x.LoadAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal("re_org_secret", options!.ApiToken);
    }

    [Fact]
    public async Task Missing_configuration_never_calls_the_provider()
    {
        var mock = new Mock<IResend>(MockBehavior.Strict);
        var gateway = Gateway(mock, new ConfigurationBuilder().Build());
        var result = await gateway.SendAsync(Message(), default);
        Assert.Equal(DeliveryOutcome.NotAttempted, result.Outcome);
        Assert.Equal("resend_not_configured", result.ErrorCode);
        mock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Http_statuses_map_to_the_outbox_verdicts()
    {
        var cases = new (HttpStatusCode Status, DeliveryOutcome Outcome, string ErrorCode)[]
        {
            (HttpStatusCode.TooManyRequests, DeliveryOutcome.NotAttempted, "resend_http_429"),
            (HttpStatusCode.InternalServerError, DeliveryOutcome.Unknown, "resend_http_500"),
            (HttpStatusCode.BadGateway, DeliveryOutcome.Unknown, "resend_http_502"),
            (HttpStatusCode.BadRequest, DeliveryOutcome.Rejected, "resend_http_400"),
            (HttpStatusCode.Unauthorized, DeliveryOutcome.Rejected, "resend_http_401"),
        };
        foreach (var (status, outcome, errorCode) in cases)
        {
            var mock = ResendReturning(
                new ResendResponse<Guid>(
                    new ResendException(status, ErrorType.ApplicationError, "provider body never logged"),
                    null
                )
            );
            var gateway = Gateway(mock, Config());
            var result = await gateway.SendAsync(Message(), default);
            Assert.Equal(outcome, result.Outcome);
            Assert.Equal(errorCode, result.ErrorCode);
        }
    }

    [Fact]
    public async Task Timeout_is_unknown_and_never_retried_automatically()
    {
        var mock = new Mock<IResend>(MockBehavior.Strict);
        mock.Setup(x =>
                x.EmailSendAsync(It.IsAny<string>(), It.IsAny<EmailMessage>(), It.IsAny<CancellationToken>())
            )
            .ThrowsAsync(new TaskCanceledException("http timeout"));
        var gateway = Gateway(mock, Config());
        var result = await gateway.SendAsync(Message(), default);
        Assert.Equal(DeliveryOutcome.Unknown, result.Outcome);
        Assert.Equal("resend_timeout", result.ErrorCode);
    }

    [Fact]
    public async Task Transport_failures_follow_the_nothing_left_rule()
    {
        var unreachable = new HttpRequestException(
            HttpRequestError.ConnectionError,
            "refused",
            new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionRefused),
            null
        );
        var mock = ResendReturning(
            new ResendResponse<Guid>(
                new ResendException(null, ErrorType.HttpSendFailed, "send failed", unreachable),
                null
            )
        );
        var gateway = Gateway(mock, Config());
        var result = await gateway.SendAsync(Message(), default);
        Assert.Equal(DeliveryOutcome.NotAttempted, result.Outcome);
        Assert.Equal("resend_unreachable", result.ErrorCode);

        var blocked = new ResendResponse<Guid>(
            new ResendException(
                null,
                ErrorType.HttpSendFailed,
                "send failed",
                new InvalidOperationException("Pedidos HTTP externos bloqueados")
            ),
            null
        );
        var guarded = ResendReturning(blocked);
        var guardedGateway = Gateway(guarded, Config());
        var guardedResult = await guardedGateway.SendAsync(Message(), default);
        Assert.Equal(DeliveryOutcome.NotAttempted, guardedResult.Outcome);
        Assert.Equal("external_http_blocked", guardedResult.ErrorCode);
    }

    [Fact]
    public async Task Logs_never_contain_the_token_recipient_or_message_content()
    {
        const string linkToken = "synthetic-link-token";
        const string html = $"<a href=\"https://example.invalid/conta#link={linkToken}\">Entrar</a>";
        var logger = new ListLogger<ResendEmailGateway>();
        var mock = ResendReturning(
            new ResendResponse<Guid>(
                new ResendException(
                    HttpStatusCode.BadRequest,
                    ErrorType.InvalidParameter,
                    $"secret provider body {html}"
                ),
                null
            )
        );
        var gateway = Gateway(mock, Config(), logger);
        var result = await gateway.SendAsync(Message() with { Html = html }, default);
        Assert.Equal(DeliveryOutcome.Rejected, result.Outcome);
        var output = string.Join('\n', logger.Entries.Select(x => x.Message));
        Assert.DoesNotContain(ApiKey, output);
        Assert.DoesNotContain("paciente", output);
        Assert.DoesNotContain("example.invalid", output);
        Assert.DoesNotContain("A sua consulta", output);
        Assert.DoesNotContain("Lembrete", output);
        Assert.DoesNotContain(linkToken, output);
        Assert.DoesNotContain(html, output);
        Assert.DoesNotContain("secret provider body", output);
    }

    private sealed class StubHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
        {
            return new HttpClient();
        }
    }

    private sealed class ListLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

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
            Entries.Add((logLevel, formatter(state, exception)));
        }
    }
}
