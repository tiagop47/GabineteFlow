using System.Net;
using System.Net.Mail;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Resend;

namespace GabineteFlow.Communications;

/// <summary>Resend emails API through the official SDK on the guarded named HTTP client.
/// The organization's stored account (Admin → Integrações → Resend) is resolved at send time and
/// takes effect without a restart; without one the platform Resend:* configuration applies.
/// Logs never carry the address, the token or the provider body.</summary>
internal sealed class ResendEmailGateway(
    IHttpClientFactory httpClients,
    IConfiguration configuration,
    IEmailAccountSource? accountSource = null,
    ILogger<ResendEmailGateway>? logger = null,
    Func<ResendClientOptions, HttpClient, IResend>? clientFactory = null
) : IEmailGateway
{
    public const string HttpClientName = "Resend";

    public async Task<GatewayResult> SendAsync(EmailSubmission message, CancellationToken ct)
    {
        EmailAccount? account = null;
        if (accountSource is not null && message.OrganizationId != Guid.Empty)
        {
            try
            {
                account = await accountSource.LoadAsync(message.OrganizationId, ct);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                // A stored account that cannot be read is never replaced by the platform credentials.
                logger?.LogWarning(
                    "Resend: conta de email da organização {OrganizationId} indisponível; email não enviado.",
                    message.OrganizationId
                );
                return new GatewayResult(
                    DeliveryOutcome.NotAttempted,
                    ErrorCode: "resend_account_unavailable"
                );
            }
        }

        return await SendWithAccountAsync(message, account, ct);
    }

    internal async Task<GatewayResult> SendWithAccountAsync(
        EmailSubmission message,
        EmailAccount? account,
        CancellationToken ct
    )
    {
        // The stored account's Resend keys win over the platform Resend:* values on every host,
        // independently of the SMS account scope that gates the channel.
        var effective = account is null
            ? configuration
            : new ConfigurationBuilder()
                .AddConfiguration(configuration)
                .AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["Resend:ApiKey"] = account.ApiKey,
                        ["Resend:FromEmail"] = account.FromEmail,
                        ["Resend:FromName"] = account.FromName ?? "",
                        ["Resend:ReplyTo"] = account.ReplyTo ?? "",
                        ["Resend:BaseUrl"] = string.IsNullOrWhiteSpace(account.BaseUrl)
                            ? EmailAccountSettings.ResendDefaultBaseUrl
                            : account.BaseUrl.Trim(),
                        ["Resend:WebhookSigningSecret"] = account.WebhookSigningSecret ?? "",
                    }
                )
                .Build();
        var apiKey = effective["Resend:ApiKey"];
        var fromEmail = effective["Resend:FromEmail"];
        if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(fromEmail))
        {
            logger?.LogWarning(
                "Resend não configurado (Resend:ApiKey / Resend:FromEmail); email não enviado."
            );
            return new GatewayResult(DeliveryOutcome.NotAttempted, ErrorCode: "resend_not_configured");
        }

        var configuredName = effective["Resend:FromName"];
        var replyTo = effective["Resend:ReplyTo"]?.Trim();
        var email = new EmailMessage
        {
            From = Address(fromEmail.Trim(), message.SenderName, configuredName),
            To = Recipient(message),
            Subject = message.Subject,
            TextBody = message.Text,
            // Echoed in webhooks: lets an unknown outcome be traced back to the outbox row.
            Tags = [new EmailTag { Name = "gf-message", Value = message.MessageId.ToString("N") }],
        };
        if (!string.IsNullOrWhiteSpace(message.Html))
        {
            email.HtmlBody = message.Html;
        }

        if (!string.IsNullOrEmpty(replyTo))
        {
            email.ReplyTo = replyTo;
        }

        var resend = ClientFor(effective);
        ResendResponse<Guid> response;
        try
        {
            response = await resend.EmailSendAsync(message.MessageId.ToString("N"), email, ct);
        }
        catch (ResendException ex)
        {
            logger?.LogWarning("Resend: {Error} na mensagem {MessageId}.", ex.ErrorType, message.MessageId);
            return Map(ex);
        }
        catch (InvalidOperationException)
        {
            // Refused by the HTTP safety handler before any byte left.
            return new GatewayResult(DeliveryOutcome.NotAttempted, ErrorCode: "external_http_blocked");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return new GatewayResult(DeliveryOutcome.Unknown, ErrorCode: "resend_timeout");
        }

        if (response.Success)
        {
            return new GatewayResult(DeliveryOutcome.Accepted, response.Content.ToString());
        }

        logger?.LogWarning(
            "Resend: {Error} na mensagem {MessageId}.",
            response.Exception?.ErrorType,
            message.MessageId
        );
        return Map(response.Exception);
    }

    // One SDK client per send: the organization's key and base URL apply immediately, and the
    // HttpClient always comes from the factory so ExternalHttpSafety guards every request.
    private IResend ClientFor(IConfiguration effective)
    {
        var options = new ResendClientOptions { ThrowExceptions = false };
        var apiKey = effective["Resend:ApiKey"]?.Trim();
        if (!string.IsNullOrEmpty(apiKey))
        {
            options.ApiToken = apiKey;
        }

        var apiUrl = effective["Resend:BaseUrl"]?.Trim();
        if (!string.IsNullOrEmpty(apiUrl))
        {
            options.ApiUrl = apiUrl;
        }

        var http = httpClients.CreateClient(HttpClientName);
        return clientFactory?.Invoke(options, http) ?? new ResendClient(new OptionsSnapshot(options), http);
    }

    private sealed class OptionsSnapshot(ResendClientOptions value) : IOptionsSnapshot<ResendClientOptions>
    {
        public ResendClientOptions Value => value;

        public ResendClientOptions Get(string? name)
        {
            return value;
        }
    }

    // 429: refused before being queued, so nothing reached the patient and a retry is safe.
    // 5xx: Resend may have stored it — the outcome is reconciled, never resent. Other 4xx: refused.
    private static GatewayResult Map(ResendException? error)
    {
        var status = error?.StatusCode;
        if (status == HttpStatusCode.TooManyRequests)
        {
            return new GatewayResult(DeliveryOutcome.NotAttempted, ErrorCode: "resend_http_429");
        }

        if (status is { } code && (int)code >= 500)
        {
            return new GatewayResult(DeliveryOutcome.Unknown, ErrorCode: $"resend_http_{(int)code}");
        }

        if (status is { } refused)
        {
            return new GatewayResult(DeliveryOutcome.Rejected, ErrorCode: $"resend_http_{(int)refused}");
        }

        // No HTTP status: the SDK wraps transport failures; the inner exception decides the verdict.
        for (var inner = error?.InnerException; inner is not null; inner = inner.InnerException)
        {
            if (inner is InvalidOperationException)
            {
                return new GatewayResult(DeliveryOutcome.NotAttempted, ErrorCode: "external_http_blocked");
            }

            if (inner is HttpRequestException http)
            {
                return TransportFailure.NothingLeft(http)
                    ? new GatewayResult(DeliveryOutcome.NotAttempted, ErrorCode: "resend_unreachable")
                    : new GatewayResult(DeliveryOutcome.Unknown, ErrorCode: "resend_timeout");
            }

            if (inner is TaskCanceledException)
            {
                return new GatewayResult(DeliveryOutcome.Unknown, ErrorCode: "resend_timeout");
            }
        }

        return new GatewayResult(DeliveryOutcome.Unknown, ErrorCode: "resend_transport_error");
    }

    private static EmailAddress Address(string email, string? senderName, string? configuredName)
    {
        var address = new EmailAddress { Email = email };
        var display = DisplayName(string.IsNullOrWhiteSpace(senderName) ? configuredName : senderName);
        if (display is not null)
        {
            address.DisplayName = display;
        }

        return address;
    }

    private static EmailAddressList Recipient(EmailSubmission message)
    {
        var recipient = new EmailAddress { Email = message.Recipient.Trim() };
        var display = DisplayName(message.RecipientName);
        if (display is not null)
        {
            recipient.DisplayName = display;
        }

        return new EmailAddressList { recipient };
    }

    // Display names come from clinic data: reject what would corrupt the From/To header instead of
    // pasting raw text. An unusable name loses only the name, never the address.
    private static string? DisplayName(string? name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Any(c => c is '"' or '<' or '>' or '\r' or '\n'))
        {
            return null;
        }

        try
        {
            _ = new MailAddress("no-reply@example.invalid", trimmed);
            return trimmed;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
