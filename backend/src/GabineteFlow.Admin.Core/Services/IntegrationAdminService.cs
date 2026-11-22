using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Domain.Exceptions;
using Microsoft.Extensions.Configuration;

namespace GabineteFlow.Admin.Core.Services;

public sealed class IntegrationAdminService(
    IAdminRepository repository,
    TimeProvider clock,
    IHttpClientFactory? httpClients = null,
    IntegrationSecretProtection? secretProtection = null,
    IConfiguration? configuration = null
)
{
    // Integrations
    private (
        string host,
        int port,
        string database,
        string user,
        int customerEntityType,
        string providerDetail,
        bool hasResendWebhookSigningSecret
    ) ExtractConfigDetails(IntegrationConnection conn)
    {
        if (conn.Provider == IntegrationProvider.USendit)
        {
            var u = IntegrationConfigSerializer.DeserializeUSendit(
                conn.EncryptedConfiguration,
                conn.OrganizationId,
                secretProtection
            );
            if (u is not null)
            {
                var endpoint = string.IsNullOrWhiteSpace(u.Endpoint)
                    ? (u.Mode == "Live" ? "https://api.usendit.pt" : "https://apitest.usendit.pt")
                    : u.Endpoint;
                return (
                    endpoint,
                    0,
                    "",
                    u.Username,
                    0,
                    $"SMS uSendit · Modo: {u.Mode} · Remetente: {u.SenderName} · Conta: {u.Username}",
                    false
                );
            }
        }

        if (conn.Provider == IntegrationProvider.Resend)
        {
            var r = IntegrationConfigSerializer.DeserializeResend(
                conn.EncryptedConfiguration,
                conn.OrganizationId,
                secretProtection
            );
            if (r is not null)
            {
                var hasWebhookSigningSecret = !string.IsNullOrWhiteSpace(r.WebhookSigningSecret);
                return (
                    string.IsNullOrWhiteSpace(r.BaseUrl) ? "https://api.resend.com" : r.BaseUrl,
                    0,
                    "",
                    r.FromEmail,
                    0,
                    $"EMAIL Resend · De: {r.FromEmail}"
                        + (string.IsNullOrWhiteSpace(r.FromName) ? "" : $" ({r.FromName})")
                        + (string.IsNullOrWhiteSpace(r.ReplyTo) ? "" : $" · Responder: {r.ReplyTo}")
                        + (hasWebhookSigningSecret ? " · webhooks assinados" : ""),
                    hasWebhookSigningSecret
                );
            }
        }

        if (conn.Provider == IntegrationProvider.Mailgun)
            return (
                "",
                0,
                "",
                "",
                0,
                "Configuração antiga por empresa, sem efeito: os envios de email usam a conta Resend da plataforma ou da empresa.",
                false
            );

        var xd = IntegrationConfigSerializer.DeserializeXd(
            conn.EncryptedConfiguration,
            conn.OrganizationId,
            secretProtection
        );
        return (
            xd?.Host ?? "",
            xd?.Port ?? 3308,
            xd?.Database ?? "xd",
            xd?.User ?? "",
            xd?.CustomerEntityType ?? 0,
            $"{xd?.Host ?? "127.0.0.1"}:{xd?.Port ?? 3308} ({xd?.Database ?? "xd"})"
                + (xd?.ContactWriteEnabled == true ? " · escreve telemóvel e email no XD" : ""),
            false
        );
    }

    public async Task<IReadOnlyList<IntegrationConnectionView>> ListIntegrationsAsync(CancellationToken ct)
    {
        var orgs = await repository.ListOrganizationsAsync(ct);
        var result = new List<IntegrationConnectionView>();

        foreach (var org in orgs)
        {
            var connections = await repository.ListIntegrationsByOrganizationAsync(org.Id, ct);
            var assigned = (
                await repository.ListIntegrationEstablishmentsAsync(
                    connections.Select(x => x.Id).ToList(),
                    ct
                )
            ).ToLookup(x => x.IntegrationId);
            foreach (var conn in connections)
            {
                var (
                    host,
                    port,
                    database,
                    user,
                    customerEntityType,
                    providerDetail,
                    hasResendWebhookSigningSecret
                ) = ExtractConfigDetails(conn);
                var estIds = assigned[conn.Id].Select(x => x.EstablishmentId).ToList();
                var estNames = assigned[conn.Id].Select(x => x.Name).ToList();

                result.Add(
                    new IntegrationConnectionView(
                        conn.Id,
                        org.Id,
                        org.LegalName,
                        conn.Name,
                        conn.Provider,
                        host,
                        port,
                        database,
                        user,
                        customerEntityType,
                        conn.Status,
                        conn.LastError,
                        conn.LastVerifiedAt,
                        conn.CreatedAt,
                        estIds,
                        estNames,
                        providerDetail,
                        hasResendWebhookSigningSecret
                    )
                );
            }
        }

        return result;
    }

    public async Task<IntegrationConnectionView?> GetIntegrationAsync(Guid id, CancellationToken ct)
    {
        var conn = await repository.GetIntegrationAsync(id, ct);
        if (conn is null)
            return null;

        var org = await repository.GetOrganizationAsync(conn.OrganizationId, ct);
        var (host, port, database, user, customerEntityType, providerDetail, hasResendWebhookSigningSecret) =
            ExtractConfigDetails(conn);
        var assigned = await repository.ListIntegrationEstablishmentsAsync([conn.Id], ct);
        var estIds = assigned.Select(x => x.EstablishmentId).ToList();
        var estNames = assigned.Select(x => x.Name).ToList();

        return new IntegrationConnectionView(
            conn.Id,
            conn.OrganizationId,
            org?.LegalName ?? "Organização",
            conn.Name,
            conn.Provider,
            host,
            port,
            database,
            user,
            customerEntityType,
            conn.Status,
            conn.LastError,
            conn.LastVerifiedAt,
            conn.CreatedAt,
            estIds,
            estNames,
            providerDetail,
            hasResendWebhookSigningSecret
        );
    }

    public async Task<IntegrationConnectionView> ConfigureXdIntegrationAsync(
        string actorId,
        Guid organizationId,
        Guid? integrationId,
        ConfigureXdIntegrationRequest request,
        IEnumerable<Guid> assignedEstablishmentIds,
        CancellationToken ct
    )
    {
        return await repository.ExecuteInTransactionAsync(
            async () =>
            {
                var org =
                    await repository.GetOrganizationAsync(organizationId, ct)
                    ?? throw new AdminNotFoundException("Organização não encontrada.");
                // Serialize all integration changes for this organization across Admin processes.
                await repository.GetSubscriptionForUpdateAsync(organizationId, ct);

                var now = clock.GetUtcNow();
                var id = integrationId ?? Guid.NewGuid();
                var existing = integrationId.HasValue
                    ? await repository.GetIntegrationAsync(integrationId.Value, ct)
                    : null;

                if (integrationId.HasValue && existing is null)
                    throw new AdminNotFoundException("Integração não encontrada.");
                if (existing?.Status == "Archived")
                    throw new AdminConflictException("A integração está arquivada; crie uma nova ligação.");
                if (existing is not null && existing.OrganizationId != organizationId)
                    throw new AdminConflictException("A integração não pertence à organização.");
                if (existing is not null && existing.Provider != IntegrationProvider.Xd)
                    throw new AdminConflictException("A integração não é uma ligação XD.");

                var estIds = assignedEstablishmentIds.Distinct().ToList();
                var owners = await repository.ListEstablishmentOwnersAsync(estIds, ct);
                if (owners.Count != estIds.Count)
                    throw new AdminNotFoundException("Estabelecimento não encontrado.");
                if (owners.Any(x => x.OrganizationId != organizationId))
                    throw new AdminConflictException("O estabelecimento não pertence à organização.");

                var password = request.Password;
                if (string.IsNullOrEmpty(password) && existing is not null)
                {
                    var prevConfig =
                        IntegrationConfigSerializer.DeserializeXd(
                            existing.EncryptedConfiguration,
                            organizationId,
                            secretProtection
                        )
                        ?? throw new AdminConflictException(
                            "Não foi possível ler a configuração XD existente. Verifique as chaves antes de guardar."
                        );
                    password = prevConfig.Password ?? "";
                }

                var config = new XdConnectionConfig(
                    request.Host.Trim(),
                    request.Port > 0 ? request.Port : 3308,
                    string.IsNullOrWhiteSpace(request.Database) ? "xd" : request.Database.Trim(),
                    request.User.Trim(),
                    password ?? "",
                    request.CustomerEntityType,
                    request.ContactWriteEnabled
                );

                var protection =
                    secretProtection
                    ?? throw new InvalidOperationException(
                        "Integration secret protection is not configured."
                    );
                var rawConfig = protection.Protect(
                    organizationId,
                    IntegrationConfigSerializer.Serialize(config),
                    IntegrationProvider.Xd
                );
                if (rawConfig.Length > 4000)
                    throw new AdminDomainException(
                        "A configuração XD excede o tamanho permitido após cifragem."
                    );

                IntegrationConnection connection;
                if (existing is not null)
                {
                    existing.Reconfigure(request.Name.Trim(), rawConfig);
                    connection = existing;
                    await repository.UpdateIntegrationConnectionAsync(connection, ct);
                }
                else
                {
                    connection = new IntegrationConnection(
                        id,
                        organizationId,
                        request.Name.Trim(),
                        IntegrationProvider.Xd,
                        rawConfig,
                        now
                    );
                    await repository.AddIntegrationConnectionAsync(connection, ct);
                }

                await AuditPriorIntegrationAssignmentsAsync(actorId, connection.Id, estIds, now, ct);
                await repository.SetEstablishmentIntegrationsAsync(connection.Id, estIds, ct);

                await repository.AddAuditEntryAsync(
                    new(
                        Guid.NewGuid(),
                        actorId,
                        existing is not null ? "Integration.Updated" : "Integration.Created",
                        "IntegrationConnection",
                        connection.Id,
                        $"Name={connection.Name},Provider={connection.Provider}",
                        now
                    ),
                    ct
                );

                return (await GetIntegrationAsync(connection.Id, ct))!;
            },
            ct
        );
    }

    public async Task<IntegrationConnectionView> ConfigureUSenditIntegrationAsync(
        string actorId,
        Guid organizationId,
        Guid? integrationId,
        ConfigureUSenditIntegrationRequest request,
        CancellationToken ct
    )
    {
        return await repository.ExecuteInTransactionAsync(
            async () =>
            {
                var org =
                    await repository.GetOrganizationAsync(organizationId, ct)
                    ?? throw new AdminNotFoundException("Organização não encontrada.");
                // Serialize all integration changes for this organization across Admin processes.
                await repository.GetSubscriptionForUpdateAsync(organizationId, ct);

                var now = clock.GetUtcNow();
                var id = integrationId ?? Guid.NewGuid();
                var existing = integrationId.HasValue
                    ? await repository.GetIntegrationAsync(integrationId.Value, ct)
                    : null;

                if (integrationId.HasValue && existing is null)
                    throw new AdminNotFoundException("Integração não encontrada.");
                if (existing?.Status == "Archived")
                    throw new AdminConflictException("A integração está arquivada; crie uma nova ligação.");
                if (existing is not null && existing.OrganizationId != organizationId)
                    throw new AdminConflictException("A integração não pertence à organização.");

                var password = request.Password;
                if (string.IsNullOrEmpty(password) && existing is not null)
                {
                    var prevConfig = IntegrationConfigSerializer.DeserializeUSendit(
                        existing.EncryptedConfiguration,
                        existing.OrganizationId,
                        secretProtection
                    );
                    password = prevConfig?.Password ?? "";
                }

                if (existing is not null && existing.Provider != IntegrationProvider.USendit)
                    throw new AdminConflictException("A ligação selecionada não é uma conta uSendit.");
                if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(password))
                    throw new AdminConflictException(
                        "Indique o utilizador e a palavra-passe do subutilizador uSendit."
                    );
                if (request.Mode is not ("Sandbox" or "Live"))
                    throw new AdminConflictException("Escolha o modo Sandbox ou Live.");
                if (string.IsNullOrWhiteSpace(request.SenderName) || request.SenderName.Trim().Length > 16)
                    throw new AdminConflictException(
                        "Indique o remetente autorizado para este subutilizador."
                    );
                var otherConnections = await repository.ListIntegrationsByOrganizationAsync(
                    organizationId,
                    ct
                );
                if (
                    otherConnections.Any(x =>
                        x.Id != existing?.Id
                        && x.Provider == IntegrationProvider.USendit
                        && x.Status != "Archived"
                    )
                )
                    throw new AdminConflictException(
                        "Esta empresa já tem uma conta uSendit. Edite a ligação existente."
                    );

                var config = new USenditConnectionConfig(
                    request.Username.Trim(),
                    password ?? "",
                    request.SenderName.Trim(),
                    request.Mode,
                    request.PricePerSegmentPortugal > 0 ? request.PricePerSegmentPortugal : 1,
                    request.PricePerSegmentInternational > 0 ? request.PricePerSegmentInternational : 4,
                    request.DailyLimitOrg > 0 ? request.DailyLimitOrg : 200,
                    request.DailyLimitPlatform > 0 ? request.DailyLimitPlatform : 1000,
                    request.Endpoint
                );

                var protection =
                    secretProtection
                    ?? throw new InvalidOperationException(
                        "Integration secret protection is not configured."
                    );
                var rawConfig = protection.Protect(
                    organizationId,
                    IntegrationConfigSerializer.SerializeUSendit(config)
                );

                IntegrationConnection connection;
                if (existing is not null)
                {
                    existing.Reconfigure(request.Name.Trim(), rawConfig);
                    connection = existing;
                    await repository.UpdateIntegrationConnectionAsync(connection, ct);
                }
                else
                {
                    connection = new IntegrationConnection(
                        id,
                        organizationId,
                        request.Name.Trim(),
                        IntegrationProvider.USendit,
                        rawConfig,
                        now
                    );
                    await repository.AddIntegrationConnectionAsync(connection, ct);
                }

                await repository.AddAuditEntryAsync(
                    new(
                        Guid.NewGuid(),
                        actorId,
                        existing is not null ? "Integration.USenditUpdated" : "Integration.USenditCreated",
                        "IntegrationConnection",
                        connection.Id,
                        $"Name={connection.Name},Mode={request.Mode},Sender={request.SenderName}",
                        now
                    ),
                    ct
                );

                return (await GetIntegrationAsync(connection.Id, ct))!;
            },
            ct
        );
    }

    public async Task<IntegrationConnectionView> ConfigureResendIntegrationAsync(
        string actorId,
        Guid organizationId,
        Guid? integrationId,
        ConfigureResendIntegrationRequest request,
        CancellationToken ct
    )
    {
        return await repository.ExecuteInTransactionAsync(
            async () =>
            {
                var org =
                    await repository.GetOrganizationAsync(organizationId, ct)
                    ?? throw new AdminNotFoundException("Organização não encontrada.");
                // Serialize all integration changes for this organization across Admin processes.
                await repository.GetSubscriptionForUpdateAsync(organizationId, ct);

                var now = clock.GetUtcNow();
                var id = integrationId ?? Guid.NewGuid();
                var existing = integrationId.HasValue
                    ? await repository.GetIntegrationAsync(integrationId.Value, ct)
                    : null;

                if (integrationId.HasValue && existing is null)
                    throw new AdminNotFoundException("Integração não encontrada.");
                if (existing?.Status == "Archived")
                    throw new AdminConflictException("A integração está arquivada; crie uma nova ligação.");
                if (existing is not null && existing.OrganizationId != organizationId)
                    throw new AdminConflictException("A integração não pertence à organização.");
                if (existing is not null && existing.Provider != IntegrationProvider.Resend)
                    throw new AdminConflictException("A ligação selecionada não é uma conta Resend.");

                // Blank secrets on edit keep the stored values, exactly like the uSendit password.
                var apiKey = request.ApiKey?.Trim() ?? "";
                var webhookSecret = request.WebhookSigningSecret?.Trim() ?? "";
                if (existing is not null)
                {
                    var prevConfig = IntegrationConfigSerializer.DeserializeResend(
                        existing.EncryptedConfiguration,
                        existing.OrganizationId,
                        secretProtection
                    );
                    if (string.IsNullOrEmpty(apiKey))
                        apiKey = prevConfig?.ApiKey ?? "";
                    if (string.IsNullOrEmpty(webhookSecret))
                        webhookSecret = prevConfig?.WebhookSigningSecret ?? "";
                }

                if (string.IsNullOrWhiteSpace(apiKey) || !apiKey.StartsWith("re_", StringComparison.Ordinal))
                    throw new AdminConflictException("Indique a chave da API Resend (re_...).");
                var fromEmail = request.FromEmail?.Trim() ?? "";
                if (
                    string.IsNullOrWhiteSpace(fromEmail)
                    || !System.Net.Mail.MailAddress.TryCreate(fromEmail, out var fromAddress)
                    || fromAddress.Address != fromEmail
                )
                    throw new AdminConflictException("Indique um remetente de email válido.");
                var replyTo = string.IsNullOrWhiteSpace(request.ReplyTo) ? null : request.ReplyTo.Trim();
                if (
                    replyTo is not null
                    && (
                        !System.Net.Mail.MailAddress.TryCreate(replyTo, out var replyAddress)
                        || replyAddress.Address != replyTo
                    )
                )
                    throw new AdminConflictException("Indique um endereço de resposta válido.");
                var baseUrl = string.IsNullOrWhiteSpace(request.BaseUrl)
                    ? null
                    : request.BaseUrl.Trim().TrimEnd('/');
                if (baseUrl is not null)
                {
                    if (
                        !Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseUri)
                        || baseUri.Scheme != Uri.UriSchemeHttps
                    )
                        throw new AdminConflictException("O endpoint Resend tem de ser HTTPS.");
                    // The transport allowlist is independent of this form: only Resend's own API
                    // host or the platform-configured Resend:BaseUrl host may receive patient email.
                    if (!AllowedResendBaseUrlHost(baseUri.Host))
                        throw new AdminConflictException(
                            "O endpoint Resend tem de ser https://api.resend.com ou o endpoint configurado na plataforma (Resend:BaseUrl)."
                        );
                }
                if (!string.IsNullOrWhiteSpace(webhookSecret) && !IsValidSvixSecret(webhookSecret))
                    throw new AdminConflictException(
                        "A assinatura de webhooks tem de ser um segredo Svix válido (whsec_... em Base64)."
                    );
                var otherConnections = await repository.ListIntegrationsByOrganizationAsync(
                    organizationId,
                    ct
                );
                if (
                    otherConnections.Any(x =>
                        x.Id != existing?.Id
                        && x.Provider == IntegrationProvider.Resend
                        && x.Status != "Archived"
                    )
                )
                    throw new AdminConflictException(
                        "Esta empresa já tem uma conta Resend. Edite a ligação existente."
                    );

                var config = new ResendConnectionConfig(
                    apiKey,
                    fromEmail,
                    string.IsNullOrWhiteSpace(request.FromName) ? null : request.FromName.Trim(),
                    replyTo,
                    baseUrl,
                    string.IsNullOrWhiteSpace(webhookSecret) ? null : webhookSecret
                );

                var protection =
                    secretProtection
                    ?? throw new InvalidOperationException(
                        "Integration secret protection is not configured."
                    );
                var rawConfig = protection.Protect(
                    organizationId,
                    IntegrationConfigSerializer.SerializeResend(config),
                    IntegrationProvider.Resend
                );
                if (rawConfig.Length > 4000)
                    throw new AdminDomainException(
                        "A configuração Resend excede o tamanho permitido após cifragem."
                    );

                IntegrationConnection connection;
                if (existing is not null)
                {
                    existing.Reconfigure(request.Name.Trim(), rawConfig);
                    connection = existing;
                    await repository.UpdateIntegrationConnectionAsync(connection, ct);
                }
                else
                {
                    connection = new IntegrationConnection(
                        id,
                        organizationId,
                        request.Name.Trim(),
                        IntegrationProvider.Resend,
                        rawConfig,
                        now
                    );
                    await repository.AddIntegrationConnectionAsync(connection, ct);
                }

                await repository.AddAuditEntryAsync(
                    new(
                        Guid.NewGuid(),
                        actorId,
                        existing is not null ? "Integration.ResendUpdated" : "Integration.ResendCreated",
                        "IntegrationConnection",
                        connection.Id,
                        $"Name={connection.Name},From={fromEmail}",
                        now
                    ),
                    ct
                );

                return (await GetIntegrationAsync(connection.Id, ct))!;
            },
            ct
        );
    }

    public async Task<TestIntegrationResult> TestXdIntegrationAsync(
        ConfigureXdIntegrationRequest request,
        CancellationToken ct
    )
    {
        try
        {
            var builder = new MySqlConnector.MySqlConnectionStringBuilder
            {
                Server = request.Host.Trim(),
                Port = (uint)(request.Port > 0 ? request.Port : 3308),
                Database = string.IsNullOrWhiteSpace(request.Database) ? "xd" : request.Database.Trim(),
                UserID = request.User.Trim(),
                Password = request.Password ?? "",
                ConnectionTimeout = 3,
                DefaultCommandTimeout = 3,
                SslMode = MySqlConnector.MySqlSslMode.Preferred,
            };

            await using var conn = new MySqlConnector.MySqlConnection(builder.ConnectionString);
            await conn.OpenAsync(ct);
            var version = conn.ServerVersion;
            await conn.CloseAsync();
            return new TestIntegrationResult(
                true,
                $"Ligação bem-sucedida! Servidor XD: MariaDB/MySQL {version}",
                version
            );
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return new TestIntegrationResult(
                false,
                "Não foi possível ligar ao XD. Verifique os dados de ligação e tente novamente.",
                null
            );
        }
    }

    public async Task<TestIntegrationResult> TestUSenditIntegrationAsync(
        ConfigureUSenditIntegrationRequest request,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(request.Password))
            return new(
                false,
                "Utilizador e palavra-passe são obrigatórios para testar a conta uSendit.",
                null
            );

        if (request.Mode is not ("Live" or "Sandbox"))
            return new(false, "Escolha o modo Sandbox ou Live.", null);

        var host = request.Mode == "Live" ? "api.usendit.pt" : "apitest.usendit.pt";
        var endpoint = string.IsNullOrWhiteSpace(request.Endpoint)
            ? $"https://{host}/v2/remoteusendit.asmx"
            : request.Endpoint.TrimEnd('/');
        if (
            !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
            || uri.Scheme != "https"
            || !uri.IsDefaultPort
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment)
            || !uri.Host.Equals(host, StringComparison.OrdinalIgnoreCase)
            || uri.AbsolutePath != "/v2/remoteusendit.asmx"
        )
            return new(false, "Use o endpoint oficial uSendit correspondente ao modo selecionado.", null);
        if (httpClients is null)
            return new(false, "O serviço de teste de credenciais não está configurado.", null);

        try
        {
            using var http = httpClients.CreateClient("USenditCredentials");
            using var content = new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["username"] = request.Username.Trim(),
                    ["password"] = request.Password,
                }
            );
            using var response = await http.PostAsync($"{endpoint}/AuthenticateUser", content, ct);
            if (!response.IsSuccessStatusCode)
                return new(
                    false,
                    $"Não foi possível validar a conta uSendit (HTTP {(int)response.StatusCode}).",
                    null
                );

            var body = await response.Content.ReadAsStringAsync(ct);
            var xml = System.Xml.Linq.XDocument.Parse(body);
            var states = xml.Descendants()
                .Where(x => x.Name.LocalName == "AuthenticateResultStatus")
                .ToArray();
            var balances = xml.Descendants().Where(x => x.Name.LocalName == "UserCredits").ToArray();
            if (states.Length != 1)
                return new(
                    false,
                    "Resposta uSendit inválida: não foi possível confirmar a autenticação.",
                    null
                );
            var state = states[0].Value.Trim();
            if (state is not ("0" or "SUCCESS"))
                return new(
                    false,
                    state switch
                    {
                        "1" or "USER_UNKNOWN" =>
                            "Credenciais recusadas pela uSendit. Verifique o utilizador e a palavra-passe.",
                        "2" or "PENDING_SMS_CONFIRMATION_CODE" =>
                            "A conta uSendit aguarda confirmação por SMS no portal do fornecedor.",
                        _ => "A uSendit não confirmou a autenticação. Tente novamente mais tarde.",
                    },
                    null
                );
            if (
                balances.Length != 1
                || !int.TryParse(
                    balances[0].Value,
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var credits
                )
                || credits < 0
            )
                return new(false, "Conta autenticada, mas a uSendit não devolveu um saldo válido.", null);
            return new(
                true,
                $"Credenciais válidas · {credits} créditos disponíveis ({request.Mode}). Não foi enviado nenhum SMS. O teste não valida o remetente nem o tipo de utilizador.",
                request.Mode,
                credits
            );
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Provider bodies and exception messages can contain credentials; never return them to the UI.
            return new(
                false,
                "Não foi possível validar a conta uSendit. Verifique a ligação e tente novamente.",
                null
            );
        }
    }

    public async Task DeleteIntegrationAsync(string actorId, Guid integrationId, CancellationToken ct)
    {
        await repository.ExecuteInTransactionAsync(
            async () =>
            {
                var conn =
                    await repository.GetIntegrationAsync(integrationId, ct)
                    ?? throw new AdminNotFoundException("Integração não encontrada.");
                await repository.GetSubscriptionForUpdateAsync(conn.OrganizationId, ct);
                conn =
                    await repository.GetIntegrationAsync(integrationId, ct)
                    ?? throw new AdminNotFoundException("Integração não encontrada.");
                if (conn.Status == "Archived")
                    return;
                foreach (
                    var establishmentId in await repository.ListEstablishmentIdsForIntegrationAsync(
                        integrationId,
                        ct
                    )
                )
                    await repository.AddAuditEntryAsync(
                        new(
                            Guid.NewGuid(),
                            actorId,
                            "Integration.AssignmentArchived",
                            "IntegrationConnection",
                            integrationId,
                            $"EstablishmentId={establishmentId}",
                            clock.GetUtcNow()
                        ),
                        ct
                    );
                await repository.DeleteIntegrationConnectionAsync(integrationId, ct);
                await repository.AddAuditEntryAsync(
                    new(
                        Guid.NewGuid(),
                        actorId,
                        "Integration.Archived",
                        "IntegrationConnection",
                        integrationId,
                        $"Name={conn.Name}",
                        clock.GetUtcNow()
                    ),
                    ct
                );
            },
            ct
        );
    }

    // Mirrors the transport allowlist of ExternalHttpSafety: api.resend.com or the platform's own
    // Resend:BaseUrl host. Anything else would let this form authorize an arbitrary destination.
    private bool AllowedResendBaseUrlHost(string host)
    {
        if (string.Equals(host, "api.resend.com", StringComparison.OrdinalIgnoreCase))
            return true;
        return Uri.TryCreate(configuration?["Resend:BaseUrl"], UriKind.Absolute, out var platform)
            && platform.Scheme == Uri.UriSchemeHttps
            && string.Equals(platform.Host, host, StringComparison.OrdinalIgnoreCase);
    }

    // Same rule as the webhook receiver: whsec_ prefix optional, Base64 payload, never empty.
    private static bool IsValidSvixSecret(string secret)
    {
        var raw = secret.Trim();
        if (raw.StartsWith("whsec_", StringComparison.Ordinal))
            raw = raw[6..];
        try
        {
            return Convert.FromBase64String(raw).Length > 0;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private async Task AuditPriorIntegrationAssignmentsAsync(
        string actorId,
        Guid connectionId,
        IReadOnlyList<Guid> establishmentIds,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        var prior = (await repository.ListEstablishmentIdsForIntegrationAsync(connectionId, ct))
            .Select(id => (EstablishmentId: id, IntegrationId: connectionId))
            .ToHashSet();
        foreach (var id in establishmentIds)
        {
            var connection = await repository.GetIntegrationByEstablishmentAsync(id, ct);
            if (connection is not null)
                prior.Add((id, connection.Id));
        }
        foreach (var pair in prior)
            await repository.AddAuditEntryAsync(
                new(
                    Guid.NewGuid(),
                    actorId,
                    "Integration.AssignmentBeforeChange",
                    "IntegrationConnection",
                    pair.IntegrationId,
                    $"EstablishmentId={pair.EstablishmentId}",
                    now
                ),
                ct
            );
        foreach (var id in establishmentIds)
            await repository.AddAuditEntryAsync(
                new(
                    Guid.NewGuid(),
                    actorId,
                    "Integration.Assigned",
                    "IntegrationConnection",
                    connectionId,
                    $"EstablishmentId={id}",
                    now
                ),
                ct
            );
    }
}
