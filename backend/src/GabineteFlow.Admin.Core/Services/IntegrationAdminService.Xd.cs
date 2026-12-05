using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Domain.Exceptions;

namespace GabineteFlow.Admin.Core.Services;

public sealed partial class IntegrationAdminService
{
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

                var protection = RequireSecretProtection();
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
