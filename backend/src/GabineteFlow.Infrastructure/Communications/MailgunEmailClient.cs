using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using GabineteFlow.Application.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Infrastructure.Communications;

public sealed class MailgunEmailClient(
    IHttpClientFactory httpClientFactory,
    IConfiguration configuration,
    ILogger<MailgunEmailClient> logger
) : IEmailClient
{
    public const string HttpClientName = "Mailgun";

    public async Task<EmailSendResult> SendEmailAsync(
        string to,
        string? toName,
        string subject,
        string body,
        string? fromEmail,
        string? fromName,
        CancellationToken ct
    )
    {
        if (!CommunicationDeliveryPolicy.SendingEnabled)
            return new EmailSendResult(false, null, CommunicationDeliveryPolicy.DisabledMessage);
        var apiKey = configuration["Mailgun:ApiKey"];
        var domain = configuration["Mailgun:Domain"];
        var defaultFromEmail = configuration["Mailgun:FromEmail"] ?? "no-reply@gabineteflow.com";
        var defaultFromName = configuration["Mailgun:FromName"] ?? "GabineteFlow";
        var baseUrl = configuration["Mailgun:BaseUrl"] ?? "https://api.mailgun.net/v3";

        var senderEmail = string.IsNullOrWhiteSpace(fromEmail) ? defaultFromEmail : fromEmail.Trim();
        var senderName = string.IsNullOrWhiteSpace(fromName) ? defaultFromName : fromName.Trim();
        var fromFormatted = $"{senderName} <{senderEmail}>";
        var toFormatted = string.IsNullOrWhiteSpace(toName) ? to.Trim() : $"{toName.Trim()} <{to.Trim()}>";

        // Without credentials nothing was sent: report a failure, never a simulated delivery.
        if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(domain))
        {
            logger.LogWarning("Mailgun não configurado (Mailgun:ApiKey / Mailgun:Domain); email não enviado.");
            return new EmailSendResult(false, null, "Fornecedor de email não configurado.");
        }

        try
        {
            var client = httpClientFactory.CreateClient(HttpClientName);
            var endpoint = $"{baseUrl.TrimEnd('/')}/{domain.Trim()}/messages";

            var formFields = new Dictionary<string, string>
            {
                ["from"] = fromFormatted,
                ["to"] = toFormatted,
                ["subject"] = subject,
                ["text"] = body
            };

            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new FormUrlEncodedContent(formFields)
            };

            // Mailgun autentica via HTTP Basic com utilizador "api" e a chave privada como password
            var basicAuth = Convert.ToBase64String(Encoding.ASCII.GetBytes($"api:{apiKey.Trim()}"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", basicAuth);

            var response = await client.SendAsync(request, ct);
            var responseBody = await response.Content.ReadAsStringAsync(ct);

            if (response.IsSuccessStatusCode)
            {
                string? messageId = null;
                try
                {
                    using var doc = JsonDocument.Parse(responseBody);
                    if (doc.RootElement.TryGetProperty("id", out var idProp))
                    {
                        messageId = idProp.GetString();
                    }
                }
                catch
                {
                    // Fallback
                }

                logger.LogInformation("[Mailgun] Email enviado com sucesso para {To}. Id: {Id}", LogMask.Contact(to), messageId ?? "ok");
                return new EmailSendResult(true, messageId ?? Guid.NewGuid().ToString("N"), null);
            }

            logger.LogError("[Mailgun] Falha no envio para {To}. Status: {Status}, Resposta: {Body}",
                to, response.StatusCode, responseBody);

            return new EmailSendResult(false, null, $"Mailgun HTTP {(int)response.StatusCode}: {responseBody}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "[Mailgun] Erro ao comunicar com Mailgun para enviar email a {To}", LogMask.Contact(to));
            return new EmailSendResult(false, null, $"Exceção ao comunicar com Mailgun: {ex.Message}");
        }
    }
}
