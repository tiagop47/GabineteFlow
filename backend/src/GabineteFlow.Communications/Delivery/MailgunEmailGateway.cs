using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Communications;

/// <summary>Mailgun messages API (HTTP Basic "api" + key). Logs never carry the address or the provider body.</summary>
internal sealed class MailgunEmailGateway(
    IHttpClientFactory httpClientFactory,
    IConfiguration configuration,
    ILogger<MailgunEmailGateway> logger
) : IEmailGateway
{
    public const string HttpClientName = "Mailgun";

    public async Task<GatewayResult> SendAsync(EmailSubmission message, CancellationToken ct)
    {
        var apiKey = configuration["Mailgun:ApiKey"];
        var domain = configuration["Mailgun:Domain"];
        if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(domain))
        {
            logger.LogWarning(
                "Mailgun não configurado (Mailgun:ApiKey / Mailgun:Domain); email não enviado."
            );
            return new(DeliveryOutcome.NotAttempted, ErrorCode: "mailgun_not_configured");
        }
        var fromEmail = string.IsNullOrWhiteSpace(configuration["Mailgun:FromEmail"])
            ? $"no-reply@{domain.Trim()}"
            : configuration["Mailgun:FromEmail"]!.Trim();
        var baseUrl = string.IsNullOrWhiteSpace(configuration["Mailgun:BaseUrl"])
            ? "https://api.mailgun.net/v3"
            : configuration["Mailgun:BaseUrl"]!;
        var to = string.IsNullOrWhiteSpace(message.RecipientName)
            ? message.Recipient.Trim()
            : $"{message.RecipientName.Trim()} <{message.Recipient.Trim()}>";
        try
        {
            var client = httpClientFactory.CreateClient(HttpClientName);
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                $"{baseUrl.TrimEnd('/')}/{domain.Trim()}/messages"
            )
            {
                Content = new FormUrlEncodedContent(
                    new Dictionary<string, string>
                    {
                        ["from"] = $"{message.SenderName} <{fromEmail}>",
                        ["to"] = to,
                        ["subject"] = message.Subject,
                        ["text"] = message.Text,
                        // Echoed in webhooks and logs on the Mailgun side: lets an unknown outcome be traced.
                        ["v:gf-message"] = message.MessageId.ToString("N"),
                    }
                ),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue(
                "Basic",
                Convert.ToBase64String(Encoding.ASCII.GetBytes($"api:{apiKey.Trim()}"))
            );
            using var response = await client.SendAsync(request, ct);
            var status = (int)response.StatusCode;
            if (response.IsSuccessStatusCode)
            {
                string? id = null;
                try
                {
                    using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                    id = document.RootElement.TryGetProperty("id", out var value) ? value.GetString() : null;
                }
                catch (JsonException)
                {
                    // Accepted (2xx) even if the body is unreadable; the id is only for tracing.
                }
                return new(DeliveryOutcome.Accepted, id);
            }
            logger.LogWarning(
                "Mailgun: HTTP {Status} para {To}.",
                status,
                LogMask.Contact(message.Recipient)
            );
            // 429/5xx: Mailgun may or may not have stored it. Other 4xx: refused.
            return status is 429 or >= 500
                ? new(DeliveryOutcome.Unknown, ErrorCode: $"mailgun_http_{status}")
                : new(DeliveryOutcome.Rejected, ErrorCode: $"mailgun_http_{status}");
        }
        catch (HttpRequestException ex) when (TransportFailure.NothingLeft(ex))
        {
            return new(DeliveryOutcome.NotAttempted, ErrorCode: "mailgun_unreachable");
        }
        catch (InvalidOperationException)
        {
            // Refused by the HTTP safety handler before any byte left.
            return new(DeliveryOutcome.NotAttempted, ErrorCode: "external_http_blocked");
        }
        catch (Exception ex)
            when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return new(DeliveryOutcome.Unknown, ErrorCode: "mailgun_timeout");
        }
    }
}
