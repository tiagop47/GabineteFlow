using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Domain.Exceptions;

namespace GabineteFlow.Admin.Core.Services;

public sealed class IntegrationAdminService(IAdminRepository repository, TimeProvider clock)
{
    // Integrations
    private static (
        string host,
        int port,
        string database,
        string user,
        int customerEntityType,
        string providerDetail
    ) ExtractConfigDetails(IntegrationConnection conn)
    {
        if (conn.Provider == IntegrationProvider.USendit)
        {
            var usendit = IntegrationConfigSerializer.DeserializeUSendit(conn.EncryptedConfiguration);
            var maskedKey = string.IsNullOrEmpty(usendit?.ApiKey)
                ? "Não configurada"
                : (usendit.ApiKey.Length > 6 ? $"{usendit.ApiKey[..3]}...{usendit.ApiKey[^3..]}" : "******");
            return (
                "",
                0,
                "",
                usendit?.Username ?? "",
                0,
                $"Remetente: {usendit?.SenderName ?? "GabineteFlow"} · Chave: {maskedKey}"
            );
        }

        if (conn.Provider == IntegrationProvider.Mailgun)
        {
            var mg = IntegrationConfigSerializer.DeserializeMailgun(conn.EncryptedConfiguration);
            var maskedKey = string.IsNullOrEmpty(mg?.ApiKey)
                ? "Não configurada"
                : (mg.ApiKey.Length > 7 ? $"{mg.ApiKey[..4]}...{mg.ApiKey[^3..]}" : "******");
            return (
                mg?.Domain ?? "",
                0,
                mg?.Region ?? "EU",
                mg?.FromEmail ?? "",
                0,
                $"Domínio: {mg?.Domain} ({mg?.Region ?? "EU"}) · Remetente: {mg?.FromName} <{mg?.FromEmail}> · Chave: {maskedKey}"
            );
        }

        var xd = IntegrationConfigSerializer.Deserialize(conn.EncryptedConfiguration);
        return (
            xd?.Host ?? "",
            xd?.Port ?? 3308,
            xd?.Database ?? "xd",
            xd?.User ?? "",
            xd?.CustomerEntityType ?? 0,
            $"{xd?.Host ?? "127.0.0.1"}:{xd?.Port ?? 3308} ({xd?.Database ?? "xd"})"
        );
    }

    public async Task<IReadOnlyList<IntegrationConnectionView>> ListIntegrationsAsync(CancellationToken ct)
    {
        var orgs = await repository.ListOrganizationsAsync(ct);
        var result = new List<IntegrationConnectionView>();

        foreach (var org in orgs)
        {
            var connections = await repository.ListIntegrationsByOrganizationAsync(org.Id, ct);
            foreach (var conn in connections)
            {
                var (host, port, database, user, customerEntityType, providerDetail) = ExtractConfigDetails(
                    conn
                );
                var estIds = await repository.ListEstablishmentIdsForIntegrationAsync(conn.Id, ct);
                var estNames = new List<string>();
                foreach (var estId in estIds)
                {
                    var est = await repository.GetEstablishmentAsync(estId, ct);
                    if (est is not null)
                        estNames.Add(est.Name);
                }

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
                        providerDetail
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
        var (host, port, database, user, customerEntityType, providerDetail) = ExtractConfigDetails(conn);
        var estIds = await repository.ListEstablishmentIdsForIntegrationAsync(conn.Id, ct);
        var estNames = new List<string>();
        foreach (var estId in estIds)
        {
            var est = await repository.GetEstablishmentAsync(estId, ct);
            if (est is not null)
                estNames.Add(est.Name);
        }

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
            providerDetail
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

                var now = clock.GetUtcNow();
                var id = integrationId ?? Guid.NewGuid();
                var existing = integrationId.HasValue
                    ? await repository.GetIntegrationAsync(integrationId.Value, ct)
                    : null;

                if (integrationId.HasValue && existing is null)
                    throw new AdminNotFoundException("Integração não encontrada.");
                if (existing?.Status == "Archived")
                    throw new AdminConflictException(
                        "A integra\u00e7\u00e3o est\u00e1 arquivada; crie uma nova liga\u00e7\u00e3o."
                    );
                if (existing is not null && existing.OrganizationId != organizationId)
                    throw new AdminConflictException("A integração não pertence à organização.");

                var estIds = assignedEstablishmentIds.Distinct().ToList();
                foreach (var estId in estIds)
                {
                    var establishment =
                        await repository.GetEstablishmentAsync(estId, ct)
                        ?? throw new AdminNotFoundException("Estabelecimento não encontrado.");
                    if (establishment.OrganizationId != organizationId)
                        throw new AdminConflictException("O estabelecimento não pertence à organização.");
                }

                var password = request.Password;
                if (string.IsNullOrEmpty(password) && existing is not null)
                {
                    var prevConfig = IntegrationConfigSerializer.Deserialize(existing.EncryptedConfiguration);
                    password = prevConfig?.Password ?? "";
                }

                var config = new XdConnectionConfig(
                    request.Host.Trim(),
                    request.Port > 0 ? request.Port : 3308,
                    string.IsNullOrWhiteSpace(request.Database) ? "xd" : request.Database.Trim(),
                    request.User.Trim(),
                    password ?? "",
                    request.CustomerEntityType
                );

                var rawConfig = IntegrationConfigSerializer.Serialize(config);

                IntegrationConnection connection;
                if (existing is not null)
                {
                    connection = new IntegrationConnection(
                        existing.Id,
                        existing.OrganizationId,
                        request.Name.Trim(),
                        IntegrationProvider.Xd,
                        rawConfig,
                        existing.CreatedAt
                    );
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

                var assignedEstablishments = new List<string>();
                foreach (var estId in estIds)
                {
                    var est = await repository.GetEstablishmentAsync(estId, ct);
                    if (est is not null)
                        assignedEstablishments.Add(est.Name);
                }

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
        var builder = new MySqlConnector.MySqlConnectionStringBuilder
        {
            Server = request.Host.Trim(),
            Port = (uint)(request.Port > 0 ? request.Port : 3308),
            Database = string.IsNullOrWhiteSpace(request.Database) ? "xd" : request.Database.Trim(),
            UserID = request.User.Trim(),
            Password = request.Password ?? "",
            ConnectionTimeout = 3,
            DefaultCommandTimeout = 3,
        };

        try
        {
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
        catch (Exception ex)
        {
            return new TestIntegrationResult(false, $"Falha na ligação ao XD: {ex.Message}", null);
        }
    }

    public async Task<IntegrationConnectionView> ConfigureUSenditIntegrationAsync(
        string actorId,
        Guid organizationId,
        Guid? integrationId,
        ConfigureUSenditIntegrationRequest request,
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

                var now = clock.GetUtcNow();
                var id = integrationId ?? Guid.NewGuid();
                var existing = integrationId.HasValue
                    ? await repository.GetIntegrationAsync(integrationId.Value, ct)
                    : null;

                if (integrationId.HasValue && existing is null)
                    throw new AdminNotFoundException("Integração não encontrada.");
                if (existing?.Status == "Archived")
                    throw new AdminConflictException(
                        "A integra\u00e7\u00e3o est\u00e1 arquivada; crie uma nova liga\u00e7\u00e3o."
                    );
                if (existing is not null && existing.OrganizationId != organizationId)
                    throw new AdminConflictException("A integração não pertence à organização.");

                var estIds = assignedEstablishmentIds.Distinct().ToList();
                foreach (var estId in estIds)
                {
                    var establishment =
                        await repository.GetEstablishmentAsync(estId, ct)
                        ?? throw new AdminNotFoundException("Estabelecimento não encontrado.");
                    if (establishment.OrganizationId != organizationId)
                        throw new AdminConflictException("O estabelecimento não pertence à organização.");
                }

                var apiKey = request.ApiKey;
                if (string.IsNullOrWhiteSpace(apiKey) && existing is not null)
                {
                    var prev = IntegrationConfigSerializer.DeserializeUSendit(
                        existing.EncryptedConfiguration
                    );
                    apiKey = prev?.ApiKey ?? "";
                }

                var config = new USenditConnectionConfig(
                    apiKey?.Trim() ?? "",
                    request.Username?.Trim(),
                    string.IsNullOrWhiteSpace(request.SenderName) ? "GabineteFlow" : request.SenderName.Trim()
                );

                var rawConfig = IntegrationConfigSerializer.SerializeUSendit(config);

                IntegrationConnection connection;
                if (existing is not null)
                {
                    connection = new IntegrationConnection(
                        existing.Id,
                        existing.OrganizationId,
                        request.Name.Trim(),
                        IntegrationProvider.USendit,
                        rawConfig,
                        existing.CreatedAt
                    );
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

                await AuditPriorIntegrationAssignmentsAsync(actorId, connection.Id, estIds, now, ct);
                await repository.SetEstablishmentIntegrationsAsync(connection.Id, estIds, ct);

                await repository.AddAuditEntryAsync(
                    new(
                        Guid.NewGuid(),
                        actorId,
                        existing is not null ? "Integration.USendit.Updated" : "Integration.USendit.Created",
                        "IntegrationConnection",
                        connection.Id,
                        $"Name={connection.Name},Sender={config.SenderName}",
                        now
                    ),
                    ct
                );

                return (await GetIntegrationAsync(connection.Id, ct))!;
            },
            ct
        );
    }

    public async Task<TestIntegrationResult> TestUSenditIntegrationAsync(
        ConfigureUSenditIntegrationRequest request,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(request.ApiKey) || request.ApiKey.Trim().Length < 6)
        {
            return new TestIntegrationResult(
                false,
                "API Key da USendit inválida. Forneça uma chave de API válida emitida pelo portal USendit.",
                null
            );
        }

        if (string.IsNullOrWhiteSpace(request.SenderName) || request.SenderName.Trim().Length > 11)
        {
            return new TestIntegrationResult(
                false,
                "O nome do remetente (Sender Name) é obrigatório e não pode exceder 11 caracteres alfanuméricos.",
                null
            );
        }

        return await Task.FromResult(
            new TestIntegrationResult(
                true,
                $"Formato da configuração USendit válido para '{request.SenderName.Trim()}'. Validação apenas local: credenciais, remetente e saldo não verificados. Envios bloqueados; nenhuma API externa foi chamada.",
                null
            )
        );
    }

    public async Task<IntegrationConnectionView> ConfigureMailgunIntegrationAsync(
        string actorId,
        Guid organizationId,
        Guid? integrationId,
        ConfigureMailgunIntegrationRequest request,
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

                var now = clock.GetUtcNow();
                var id = integrationId ?? Guid.NewGuid();
                var existing = integrationId.HasValue
                    ? await repository.GetIntegrationAsync(integrationId.Value, ct)
                    : null;

                if (integrationId.HasValue && existing is null)
                    throw new AdminNotFoundException("Integração não encontrada.");
                if (existing?.Status == "Archived")
                    throw new AdminConflictException(
                        "A integra\u00e7\u00e3o est\u00e1 arquivada; crie uma nova liga\u00e7\u00e3o."
                    );
                if (existing is not null && existing.OrganizationId != organizationId)
                    throw new AdminConflictException("A integração não pertence à organização.");

                var estIds = assignedEstablishmentIds.Distinct().ToList();
                foreach (var estId in estIds)
                {
                    var establishment =
                        await repository.GetEstablishmentAsync(estId, ct)
                        ?? throw new AdminNotFoundException("Estabelecimento não encontrado.");
                    if (establishment.OrganizationId != organizationId)
                        throw new AdminConflictException("O estabelecimento não pertence à organização.");
                }

                var apiKey = request.ApiKey;
                if (string.IsNullOrWhiteSpace(apiKey) && existing is not null)
                {
                    var prev = IntegrationConfigSerializer.DeserializeMailgun(
                        existing.EncryptedConfiguration
                    );
                    apiKey = prev?.ApiKey ?? "";
                }

                var config = new MailgunConnectionConfig(
                    apiKey?.Trim() ?? "",
                    request.Domain.Trim(),
                    string.IsNullOrWhiteSpace(request.Region)
                        ? "EU"
                        : request.Region.Trim().ToUpperInvariant(),
                    request.FromEmail.Trim(),
                    string.IsNullOrWhiteSpace(request.FromName) ? "GabineteFlow" : request.FromName.Trim()
                );

                var rawConfig = IntegrationConfigSerializer.SerializeMailgun(config);

                IntegrationConnection connection;
                if (existing is not null)
                {
                    connection = new IntegrationConnection(
                        existing.Id,
                        existing.OrganizationId,
                        request.Name.Trim(),
                        IntegrationProvider.Mailgun,
                        rawConfig,
                        existing.CreatedAt
                    );
                    await repository.UpdateIntegrationConnectionAsync(connection, ct);
                }
                else
                {
                    connection = new IntegrationConnection(
                        id,
                        organizationId,
                        request.Name.Trim(),
                        IntegrationProvider.Mailgun,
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
                        existing is not null ? "Integration.Mailgun.Updated" : "Integration.Mailgun.Created",
                        "IntegrationConnection",
                        connection.Id,
                        $"Name={connection.Name},Domain={config.Domain}",
                        now
                    ),
                    ct
                );

                return (await GetIntegrationAsync(connection.Id, ct))!;
            },
            ct
        );
    }

    public async Task<TestIntegrationResult> TestMailgunIntegrationAsync(
        ConfigureMailgunIntegrationRequest request,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(request.ApiKey) || request.ApiKey.Trim().Length < 8)
        {
            return new TestIntegrationResult(
                false,
                "API Key do Mailgun inválida. A chave deve conter o token emitido pelo Mailgun.",
                null
            );
        }

        if (string.IsNullOrWhiteSpace(request.Domain) || !request.Domain.Contains('.'))
        {
            return new TestIntegrationResult(
                false,
                "Domínio de envio inválido. Forneça um domínio ou subdomínio válido configurado no Mailgun (ex: mg.gabineteflow.pt).",
                null
            );
        }

        if (string.IsNullOrWhiteSpace(request.FromEmail) || !request.FromEmail.Contains('@'))
        {
            return new TestIntegrationResult(false, "E-mail de remetente padrão inválido.", null);
        }

        var regionLabel = request.Region.Equals("EU", StringComparison.OrdinalIgnoreCase)
            ? "Europa (api.eu.mailgun.net - RGPD Compliant)"
            : "EUA (api.mailgun.net)";

        return await Task.FromResult(
            new TestIntegrationResult(
                true,
                $"Formato da configuração Mailgun válido para '{request.Domain.Trim()}' na região {regionLabel}. Validação apenas local: credenciais e domínio não verificados no fornecedor. Envios bloqueados; nenhuma API externa foi chamada.",
                null
            )
        );
    }

    public async Task DeleteIntegrationAsync(string actorId, Guid integrationId, CancellationToken ct)
    {
        await repository.ExecuteInTransactionAsync(
            async () =>
            {
                var conn =
                    await repository.GetIntegrationAsync(integrationId, ct)
                    ?? throw new AdminNotFoundException("Integra\u00e7\u00e3o n\u00e3o encontrada.");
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
