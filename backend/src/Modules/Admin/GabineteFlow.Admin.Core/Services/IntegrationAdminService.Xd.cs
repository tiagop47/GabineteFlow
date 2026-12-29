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
        return await transactions.ExecuteInTransactionAsync(
            async () =>
            {
                var existing = await LoadEditableIntegrationAsync(
                    organizationId,
                    integrationId,
                    IntegrationProvider.Xd,
                    "A integração não é uma ligação XD.",
                    ct
                );

                var estIds = await ResolveValidatedXdEstablishmentsAsync(
                    organizationId,
                    assignedEstablishmentIds,
                    ct
                );
                var rawConfig = ProtectXdConfig(organizationId, existing, request);

                var now = clock.GetUtcNow();
                var connection = await SaveIntegrationConnectionAsync(
                    existing,
                    organizationId,
                    request.Name.Trim(),
                    IntegrationProvider.Xd,
                    rawConfig,
                    now,
                    ct
                );

                await AuditPriorIntegrationAssignmentsAsync(actorId, connection.Id, estIds, now, ct);
                await integrations.SetEstablishmentIntegrationsAsync(connection.Id, estIds, ct);

                await AddIntegrationAuditAsync(
                    actorId,
                    existing is not null ? "Integration.Updated" : "Integration.Created",
                    connection.Id,
                    $"Name={connection.Name},Provider={connection.Provider}",
                    now,
                    ct
                );

                return (await GetIntegrationAsync(connection.Id, ct))!;
            },
            ct
        );
    }

    private async Task<List<Guid>> ResolveValidatedXdEstablishmentsAsync(
        Guid organizationId,
        IEnumerable<Guid> assignedEstablishmentIds,
        CancellationToken ct
    )
    {
        var estIds = assignedEstablishmentIds.Distinct().ToList();
        var owners = await integrations.ListEstablishmentOwnersAsync(estIds, ct);
        if (owners.Count != estIds.Count)
        {
            throw new AdminNotFoundException("Estabelecimento não encontrado.");
        }

        if (owners.Any(x => x.OrganizationId != organizationId))
        {
            throw new AdminConflictException("O estabelecimento não pertence à organização.");
        }

        return estIds;
    }

    private string ProtectXdConfig(
        Guid organizationId,
        IntegrationConnection? existing,
        ConfigureXdIntegrationRequest request
    )
    {
        var password = ResolveXdPassword(organizationId, existing, request.Password);
        var config = new XdConnectionConfig(
            request.Host.Trim(),
            request.Port > 0 ? request.Port : 3308,
            string.IsNullOrWhiteSpace(request.Database) ? "xd" : request.Database.Trim(),
            request.User.Trim(),
            password,
            request.CustomerEntityType,
            request.ContactWriteEnabled
        );

        var rawConfig = RequireSecretProtection()
            .Protect(organizationId, IntegrationConfigSerializer.Serialize(config), IntegrationProvider.Xd);
        if (rawConfig.Length > 4000)
        {
            throw new AdminDomainException("A configuração XD excede o tamanho permitido após cifragem.");
        }

        return rawConfig;
    }

    private string ResolveXdPassword(
        Guid organizationId,
        IntegrationConnection? existing,
        string? requestedPassword
    )
    {
        if (!string.IsNullOrEmpty(requestedPassword) || existing is null)
        {
            return requestedPassword ?? "";
        }

        var prevConfig =
            IntegrationConfigSerializer.DeserializeXd(
                existing.EncryptedConfiguration,
                organizationId,
                secretProtection
            )
            ?? throw new AdminConflictException(
                "Não foi possível ler a configuração XD existente. Verifique as chaves antes de guardar."
            );
        return prevConfig.Password ?? "";
    }

    public Task<TestIntegrationResult> TestXdIntegrationAsync(
        ConfigureXdIntegrationRequest request,
        CancellationToken ct
    )
    {
        return xdConnectionTester is not null
            ? xdConnectionTester.TestConnectionAsync(request, ct)
            : throw new InvalidOperationException("IXdConnectionTester não está registado.");
    }

    private async Task AuditPriorIntegrationAssignmentsAsync(
        string actorId,
        Guid connectionId,
        IReadOnlyList<Guid> establishmentIds,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        var prior = (await integrations.ListEstablishmentIdsForIntegrationAsync(connectionId, ct))
            .Select(id => (EstablishmentId: id, IntegrationId: connectionId))
            .ToHashSet();
        foreach (var id in establishmentIds)
        {
            var connection = await integrations.GetIntegrationByEstablishmentAsync(id, ct);
            if (connection is not null)
            {
                prior.Add((id, connection.Id));
            }
        }

        foreach (var pair in prior)
        {
            await audit.AddAuditEntryAsync(
                new CommercialAuditEntry(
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
        }

        foreach (var id in establishmentIds)
        {
            await audit.AddAuditEntryAsync(
                new CommercialAuditEntry(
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
}
