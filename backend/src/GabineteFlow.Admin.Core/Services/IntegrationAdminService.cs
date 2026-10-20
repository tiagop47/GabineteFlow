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
        // Former per-organization SMS/email gateways: SMS and email now use the platform's central
        // provider accounts (communications module). Rows are kept only so they can be archived.
        if (conn.Provider is IntegrationProvider.USendit or IntegrationProvider.Mailgun)
            return (
                "",
                0,
                "",
                "",
                0,
                "Configuração antiga por empresa, sem efeito: os envios usam a conta central da plataforma."
            );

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
