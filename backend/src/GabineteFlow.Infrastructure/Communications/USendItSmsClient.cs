using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Application.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Infrastructure.Communications;

public sealed class USendItSmsClient(
    IHttpClientFactory httpClientFactory,
    IConfiguration configuration,
    ILogger<USendItSmsClient> logger
) : ISmsClient
{
    public const string HttpClientName = "USendIt";

    public async Task<SmsSendResult> SendSmsAsync(
        string to,
        string message,
        string? senderName,
        CancellationToken ct
    )
    {
        if (!CommunicationDeliveryPolicy.SendingEnabled)
            return new SmsSendResult(false, null, CommunicationDeliveryPolicy.DisabledMessage);
        var apiKey = configuration["USendit:ApiKey"];
        var configuredSender = configuration["USendit:SenderName"] ?? "Gabinete";
        var sender = string.IsNullOrWhiteSpace(senderName) ? configuredSender : senderName.Trim();
        var apiUrl = configuration["USendit:ApiUrl"] ?? "https://api.usendit.com/v1/sms";

        // Without credentials nothing was sent: report a failure, never a simulated delivery.
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            logger.LogWarning("USendit não configurado (USendit:ApiKey); SMS não enviado.");
            return new SmsSendResult(false, null, "Fornecedor de SMS não configurado.");
        }

        try
        {
            var client = httpClientFactory.CreateClient(HttpClientName);
            var payload = new
            {
                to = to,
                text = message,
                from = sender
            };

            using var request = new HttpRequestMessage(HttpMethod.Post, apiUrl)
            {
                Content = JsonContent.Create(payload)
            };

            // USendIt suporta autenticação via Bearer token ou header de API Key
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            request.Headers.TryAddWithoutValidation("X-API-Key", apiKey);

            var response = await client.SendAsync(request, ct);
            var body = await response.Content.ReadAsStringAsync(ct);

            if (response.IsSuccessStatusCode)
            {
                string? messageId = null;
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.TryGetProperty("id", out var idProp))
                    {
                        messageId = idProp.GetString();
                    }
                    else if (doc.RootElement.TryGetProperty("messageId", out var msgIdProp))
                    {
                        messageId = msgIdProp.GetString();
                    }
                }
                catch
                {
                    // Se não for JSON, usamos o body ou um identificador gerado
                }

                logger.LogInformation("[USendIt] SMS enviado com sucesso para {To}. Id: {Id}", LogMask.Contact(to), messageId ?? "ok");
                return new SmsSendResult(true, messageId ?? Guid.NewGuid().ToString("N"), null);
            }

            logger.LogError("[USendIt] Falha no envio para {To}. Status: {Status}, Resposta: {Body}",
                to, response.StatusCode, body);

            return new SmsSendResult(false, null, $"USendIt HTTP {(int)response.StatusCode}: {body}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "[USendIt] Erro de rede ou exceção ao enviar SMS para {To}", LogMask.Contact(to));
            return new SmsSendResult(false, null, $"Exceção ao comunicar com USendIt: {ex.Message}");
        }
    }
}
