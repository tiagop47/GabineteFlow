using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Domain.Exceptions;

namespace GabineteFlow.Admin.Core.Services;

public sealed partial class IntegrationAdminService
{
    public async Task<IntegrationConnectionView> ConfigureResendIntegrationAsync(
        string actorId,
        Guid organizationId,
        Guid? integrationId,
        ConfigureResendIntegrationRequest request,
        CancellationToken ct
    )
    {
        return await transactions.ExecuteInTransactionAsync(
            async () =>
            {
                var existing = await LoadEditableIntegrationAsync(
                    organizationId,
                    integrationId,
                    IntegrationProvider.Resend,
                    "A ligação selecionada não é uma conta Resend.",
                    ct
                );

                var (apiKey, webhookSecret) = ResolveResendSecrets(existing, request);
                var config = BuildValidatedResendConfig(request, apiKey, webhookSecret);
                await EnsureSingleActiveProviderAsync(
                    organizationId,
                    existing?.Id,
                    IntegrationProvider.Resend,
                    "Esta empresa já tem uma conta Resend. Edite a ligação existente.",
                    ct
                );

                var rawConfig = RequireSecretProtection()
                    .Protect(
                        organizationId,
                        IntegrationConfigSerializer.SerializeResend(config),
                        IntegrationProvider.Resend
                    );
                if (rawConfig.Length > 4000)
                {
                    throw new AdminDomainException(
                        "A configuração Resend excede o tamanho permitido após cifragem."
                    );
                }

                var now = clock.GetUtcNow();
                var connection = await SaveIntegrationConnectionAsync(
                    existing,
                    organizationId,
                    request.Name.Trim(),
                    IntegrationProvider.Resend,
                    rawConfig,
                    now,
                    ct
                );

                await AddIntegrationAuditAsync(
                    actorId,
                    existing is not null ? "Integration.ResendUpdated" : "Integration.ResendCreated",
                    connection.Id,
                    $"Name={connection.Name},From={config.FromEmail}",
                    now,
                    ct
                );

                return (await GetIntegrationAsync(connection.Id, ct))!;
            },
            ct
        );
    }

    // Blank secrets on edit keep the stored values, exactly like the uSendit password.
    private (string ApiKey, string WebhookSecret) ResolveResendSecrets(
        IntegrationConnection? existing,
        ConfigureResendIntegrationRequest request
    )
    {
        var apiKey = request.ApiKey?.Trim() ?? "";
        var webhookSecret = request.WebhookSigningSecret?.Trim() ?? "";
        if (existing is null)
        {
            return (apiKey, webhookSecret);
        }

        var prevConfig = IntegrationConfigSerializer.DeserializeResend(
            existing.EncryptedConfiguration,
            existing.OrganizationId,
            secretProtection
        );
        if (prevConfig is null && (string.IsNullOrEmpty(apiKey) || string.IsNullOrEmpty(webhookSecret)))
        {
            throw new AdminConflictException(
                "Não foi possível ler a configuração Resend guardada para preservar os segredos. Volte a indicar a chave da API e o segredo de assinatura de webhooks."
            );
        }

        if (string.IsNullOrEmpty(apiKey))
        {
            apiKey = prevConfig?.ApiKey ?? "";
        }

        if (string.IsNullOrEmpty(webhookSecret))
        {
            webhookSecret = prevConfig?.WebhookSigningSecret ?? "";
        }

        return (apiKey, webhookSecret);
    }

    private ResendConnectionConfig BuildValidatedResendConfig(
        ConfigureResendIntegrationRequest request,
        string apiKey,
        string webhookSecret
    )
    {
        if (string.IsNullOrWhiteSpace(apiKey) || !apiKey.StartsWith("re_", StringComparison.Ordinal))
        {
            throw new AdminConflictException("Indique a chave da API Resend (re_...).");
        }

        var fromEmail = request.FromEmail?.Trim() ?? "";
        if (!IsValidEmail(fromEmail))
        {
            throw new AdminConflictException("Indique um remetente de email válido.");
        }

        var replyTo = string.IsNullOrWhiteSpace(request.ReplyTo) ? null : request.ReplyTo.Trim();
        if (replyTo is not null && !IsValidEmail(replyTo))
        {
            throw new AdminConflictException("Indique um endereço de resposta válido.");
        }

        var baseUrl = NormalizeAndValidateResendBaseUrl(request.BaseUrl);
        if (!string.IsNullOrWhiteSpace(webhookSecret) && !IsValidSvixSecret(webhookSecret))
        {
            throw new AdminConflictException(
                "A assinatura de webhooks tem de ser um segredo Svix válido (whsec_... em Base64)."
            );
        }

        return new ResendConnectionConfig(
            apiKey,
            fromEmail,
            string.IsNullOrWhiteSpace(request.FromName) ? null : request.FromName.Trim(),
            replyTo,
            baseUrl,
            string.IsNullOrWhiteSpace(webhookSecret) ? null : webhookSecret
        );
    }

    private string? NormalizeAndValidateResendBaseUrl(string? rawBaseUrl)
    {
        if (string.IsNullOrWhiteSpace(rawBaseUrl))
        {
            return null;
        }

        var baseUrl = rawBaseUrl.Trim().TrimEnd('/');
        if (
            !Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseUri)
            || baseUri.Scheme != Uri.UriSchemeHttps
        )
        {
            throw new AdminConflictException("O endpoint Resend tem de ser HTTPS.");
        }

        if (!IsStrictHttpsOrigin(baseUri))
        {
            throw new AdminConflictException(
                "O endpoint Resend tem de ser um URL HTTPS válido sem credenciais, porta personalizada, parâmetros ou caminho."
            );
        }

        // The transport allowlist is independent of this form: only Resend's own API
        // host or the platform-configured Resend:BaseUrl host may receive patient email.
        if (!AllowedResendBaseUrlHost(baseUri.Host))
        {
            throw new AdminConflictException(
                "O endpoint Resend tem de ser https://api.resend.com ou o endpoint configurado na plataforma (Resend:BaseUrl)."
            );
        }

        return baseUrl;
    }

    private static bool IsStrictHttpsOrigin(Uri uri)
    {
        return uri.Scheme == Uri.UriSchemeHttps
            && uri.IsDefaultPort
            && string.IsNullOrEmpty(uri.UserInfo)
            && string.IsNullOrEmpty(uri.Query)
            && string.IsNullOrEmpty(uri.Fragment)
            && uri.AbsolutePath == "/";
    }

    private static bool IsValidEmail(string value)
    {
        return !string.IsNullOrWhiteSpace(value)
            && System.Net.Mail.MailAddress.TryCreate(value, out var address)
            && address.Address == value;
    }

    // Mirrors the transport allowlist of ExternalHttpSafety: api.resend.com or the platform's own
    // Resend:BaseUrl host. Anything else would let this form authorize an arbitrary destination.
    private bool AllowedResendBaseUrlHost(string host)
    {
        if (string.Equals(host, "api.resend.com", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return Uri.TryCreate(configuration?["Resend:BaseUrl"], UriKind.Absolute, out var platform)
            && IsStrictHttpsOrigin(platform)
            && string.Equals(platform.Host, host, StringComparison.OrdinalIgnoreCase);
    }

    // Same rule as the webhook receiver: whsec_ prefix optional, Base64 payload, never empty.
    private static bool IsValidSvixSecret(string secret)
    {
        var raw = secret.Trim();
        if (raw.StartsWith("whsec_", StringComparison.Ordinal))
        {
            raw = raw[6..];
        }

        try
        {
            return Convert.FromBase64String(raw).Length > 0;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
