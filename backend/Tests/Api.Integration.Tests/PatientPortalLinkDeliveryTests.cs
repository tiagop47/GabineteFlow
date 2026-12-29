using System.Net;
using System.Text.RegularExpressions;
using GabineteFlow.Communications;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using Resend;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class PatientPortalLinkDeliveryTests
{
    [Theory]
    [InlineData(null, "GabineteFlow", "")]
    [InlineData(" \r\n ", "GabineteFlow", "")]
    [InlineData(" Clínica & Bem-Estar ", "Clínica & Bem-Estar", " de Clínica & Bem-Estar")]
    [InlineData(
        "<script>alert(1)</script>\r\nBcc:evil",
        "<script>alert(1)</script>Bcc:evil",
        " de <script>alert(1)</script>Bcc:evil"
    )]
    public async Task Sends_both_email_bodies_to_resend_with_safe_branding(
        string? clinicName,
        string displayName,
        string clinicSuffix
    )
    {
        var organizationId = Guid.NewGuid();
        const string email = "pessoa@example.invalid";
        var link = new Uri(
            "https://example.invalid/marcar/gabinete/conta#link=synthetic-token&resume=synthetic-resume"
        );
        var configuration = new ConfigurationManager
        {
            ["PatientPortal:EmailTrackingDisabled"] = "true",
            ["Resend:ApiKey"] = "re_synthetic",
            ["Resend:FromEmail"] = "envio@example.invalid",
        };
        var gate = new Mock<IDeliveryGate>();
        gate.Setup(x => x.ChannelReady("email")).Returns(true);
        var safeguards = new Mock<ISendSafeguards>();
        safeguards.Setup(x => x.RecipientAllowed("email", email)).Returns(true);
        safeguards
            .Setup(x => x.TryConsumeQuotaAsync(organizationId, It.IsAny<Guid>(), "email", 1, default))
            .ReturnsAsync(true);
        EmailMessage? sent = null;
        var resend = new Mock<IResend>(MockBehavior.Strict);
        resend
            .Setup(x => x.EmailSendAsync(It.IsAny<string>(), It.IsAny<EmailMessage>(), default))
            .Callback<string, EmailMessage, CancellationToken>((_, message, _) => sent = message)
            .ReturnsAsync(new ResendResponse<Guid>(Guid.NewGuid(), null));
        using var http = new HttpClient();
        var httpClients = new Mock<IHttpClientFactory>();
        httpClients.Setup(x => x.CreateClient(ResendEmailGateway.HttpClientName)).Returns(http);
        var gateway = new ResendEmailGateway(
            httpClients.Object,
            configuration,
            clientFactory: (_, _) => resend.Object
        );
        var logger = new CapturingLogger();
        var delivery = new PatientPortalLinkDelivery(
            gate.Object,
            safeguards.Object,
            gateway,
            configuration,
            logger: logger
        );

        Assert.True(await delivery.SendAsync(organizationId, email, link, default, clinicName));

        Assert.NotNull(sent);
        Assert.Equal($"O seu link de acesso — {displayName}", sent.Subject);
        Assert.Equal(
            $"""
            Olá,

            Para aceder à sua Área de cliente{clinicSuffix}, abra este link:
            {link.AbsoluteUri}

            Este link expira em 15 minutos e só pode ser usado uma vez.
            Se não pediu este acesso, pode ignorar este email com segurança.
            """.ReplaceLineEndings("\n"),
            sent.TextBody?.ReplaceLineEndings("\n")
        );
        var html = Assert.IsType<string>(sent.HtmlBody);
        var encodedUrl = WebUtility.HtmlEncode(link.AbsoluteUri);
        Assert.Contains(WebUtility.HtmlEncode(displayName), html);
        Assert.Contains(
            $"Para aceder à sua Área de cliente{WebUtility.HtmlEncode(clinicSuffix)}, selecione o botão abaixo.",
            html
        );
        Assert.Contains("<h1", html);
        Assert.Contains(">Aceder à sua Área de cliente</h1>", html);
        Assert.Matches(
            $"""<a href="{Regex.Escape(encodedUrl)}" style="[^"]*background-color: #1B4332;[^"]*">Entrar na Área de cliente</a>""",
            html
        );
        Assert.Contains("Este link expira em 15 minutos e só pode ser usado uma vez.", html);
        Assert.Contains("Se não pediu este acesso, pode ignorar este email com segurança.", html);
        Assert.Contains("Se o botão não abrir, copie este endereço para o navegador:", html);
        Assert.Contains($">{encodedUrl}</a>", html);
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<img", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(email, html);
        Assert.DoesNotContain(email, sent.TextBody!);
        Assert.Empty(logger.Entries);
    }

    [Theory]
    [InlineData("tracking_not_confirmed")]
    [InlineData("channel_not_ready")]
    [InlineData("account_load_failed")]
    [InlineData("provider_blocked")]
    [InlineData("quota_exhausted")]
    [InlineData("gateway_rejected")]
    public async Task Logs_only_technical_details_when_link_delivery_is_unavailable(string reason)
    {
        var organizationId = Guid.NewGuid();
        const string email = "pessoa@example.invalid";
        const string secret = "synthetic-private-value";
        const string clinic = "Clínica Exemplo";
        var link = new Uri($"https://example.invalid/conta#link={secret}");
        var diagnostics = $"{email} {link.AbsoluteUri} {secret} {clinic}";
        var logger = new CapturingLogger();
        var safeguards = new Mock<ISendSafeguards>();
        safeguards.Setup(x => x.RecipientAllowed("email", email)).Returns(true);
        safeguards
            .Setup(x => x.BlockedUntilAsync("email", default))
            .ReturnsAsync(reason == "provider_blocked" ? DateTimeOffset.UtcNow.AddMinutes(1) : null);
        safeguards
            .Setup(x => x.TryConsumeQuotaAsync(organizationId, It.IsAny<Guid>(), "email", 1, default))
            .ReturnsAsync(reason != "quota_exhausted");
        var gateway = new Mock<IEmailGateway>();
        gateway
            .Setup(x => x.SendAsync(It.IsAny<EmailSubmission>(), default))
            .ReturnsAsync(new GatewayResult(DeliveryOutcome.Rejected, ErrorCode: diagnostics));
        var account = new Mock<IEmailAccountSource>();
        if (reason == "account_load_failed")
        {
            account
                .Setup(x => x.LoadAsync(organizationId, default))
                .ThrowsAsync(new InvalidOperationException(diagnostics, new Exception(diagnostics)));
        }

        var configuration = new ConfigurationManager
        {
            ["PatientPortal:EmailTrackingDisabled"] = (reason != "tracking_not_confirmed").ToString(),
            ["Communications:Delivery:Mode"] = "Live",
            ["Communications:RestrictRecipients"] = "false",
            ["Communications:RecipientHashKey"] = new string('x', 32),
            ["Communications:Limits:EmailsPerOrganizationPerDay"] = "2",
            ["Communications:Limits:EmailsPlatformPerDay"] = "2",
            ["Resend:ApiKey"] = secret,
            ["Resend:FromEmail"] = email,
            ["Resend:WebhookSigningSecret"] = reason == "channel_not_ready" ? null : "whsec_dGVzdA==",
        };
        var delivery = new PatientPortalLinkDelivery(
            new DeliveryConfiguration(configuration),
            safeguards.Object,
            gateway.Object,
            configuration,
            accountSource: account.Object,
            logger: logger
        );

        var readyOrSent = reason is "tracking_not_confirmed" or "channel_not_ready"
            ? delivery.IsReady(organizationId)
            : await delivery.SendAsync(organizationId, email, link, default, clinic);

        Assert.False(readyOrSent);
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Null(entry.Exception);
        Assert.Equal(organizationId, entry.Properties["OrganizationId"]);
        Assert.Equal(reason, entry.Properties["Reason"]);
        if (reason == "channel_not_ready")
        {
            Assert.Contains(
                Assert.IsAssignableFrom<IReadOnlyList<string>>(entry.Properties["Missing"]),
                item => item.Contains("Resend__WebhookSigningSecret")
            );
        }
        else
        {
            Assert.Null(entry.Properties["Missing"]);
        }

        foreach (var value in new[] { email, link.AbsoluteUri, secret, clinic })
        {
            Assert.DoesNotContain(value, entry.Message);
            Assert.DoesNotContain(
                entry.Properties.Values,
                property => property?.ToString()?.Contains(value) == true
            );
        }
    }

    private sealed class CapturingLogger : ILogger<PatientPortalLinkDelivery>
    {
        public List<(
            LogLevel Level,
            Exception? Exception,
            string Message,
            Dictionary<string, object?> Properties
        )> Entries { get; } = [];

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
            Entries.Add(
                (
                    logLevel,
                    exception,
                    formatter(state, exception),
                    ((IEnumerable<KeyValuePair<string, object?>>)state!).ToDictionary()
                )
            );
        }
    }
}
