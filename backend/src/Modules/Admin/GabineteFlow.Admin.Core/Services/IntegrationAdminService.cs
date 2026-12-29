using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Domain.Exceptions;
using Microsoft.Extensions.Configuration;

namespace GabineteFlow.Admin.Core.Services;

public sealed partial class IntegrationAdminService(
    IAdminIntegrationRepository integrations,
    IAdminOrganizationRepository organizations,
    IAdminSubscriptionRepository subscriptions,
    IAdminAuditRepository audit,
    IAdminTransactionRunner transactions,
    TimeProvider clock,
    IHttpClientFactory? httpClients = null,
    IntegrationSecretProtection? secretProtection = null,
    IConfiguration? configuration = null,
    IXdConnectionTester? xdConnectionTester = null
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
                    ? u.Mode == "Live"
                        ? "https://api.usendit.pt"
                        : "https://apitest.usendit.pt"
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
        {
            return (
                "",
                0,
                "",
                "",
                0,
                "Configuração antiga por empresa, sem efeito: os envios de email usam a conta Resend da plataforma ou da empresa.",
                false
            );
        }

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
        var orgs = await organizations.ListOrganizationsAsync(ct);
        var result = new List<IntegrationConnectionView>();

        foreach (var org in orgs)
        {
            var connections = await integrations.ListIntegrationsByOrganizationAsync(org.Id, ct);
            var assigned = (
                await integrations.ListIntegrationEstablishmentsAsync(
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
        var conn = await integrations.GetIntegrationAsync(id, ct);
        if (conn is null)
        {
            return null;
        }

        var org = await organizations.GetOrganizationAsync(conn.OrganizationId, ct);
        var (host, port, database, user, customerEntityType, providerDetail, hasResendWebhookSigningSecret) =
            ExtractConfigDetails(conn);
        var assigned = await integrations.ListIntegrationEstablishmentsAsync([conn.Id], ct);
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

    public async Task DeleteIntegrationAsync(string actorId, Guid integrationId, CancellationToken ct)
    {
        await transactions.ExecuteInTransactionAsync(
            async () =>
            {
                var conn =
                    await integrations.GetIntegrationAsync(integrationId, ct)
                    ?? throw new AdminNotFoundException("Integração não encontrada.");
                await subscriptions.GetSubscriptionForUpdateAsync(conn.OrganizationId, ct);
                conn =
                    await integrations.GetIntegrationAsync(integrationId, ct)
                    ?? throw new AdminNotFoundException("Integração não encontrada.");
                if (conn.Status == "Archived")
                {
                    return;
                }

                if (conn.Provider == IntegrationProvider.USendit)
                {
                    await EnsureSmsAccountCanChangeAsync(conn.OrganizationId, ct);
                }

                foreach (
                    var establishmentId in await integrations.ListEstablishmentIdsForIntegrationAsync(
                        integrationId,
                        ct
                    )
                )
                {
                    await audit.AddAuditEntryAsync(
                        new CommercialAuditEntry(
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
                }

                await integrations.DeleteIntegrationConnectionAsync(integrationId, ct);
                await audit.AddAuditEntryAsync(
                    new CommercialAuditEntry(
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

    private async Task<IntegrationConnection?> LoadEditableIntegrationAsync(
        Guid organizationId,
        Guid? integrationId,
        IntegrationProvider expectedProvider,
        string wrongProviderMessage,
        CancellationToken ct
    )
    {
        _ =
            await organizations.GetOrganizationAsync(organizationId, ct)
            ?? throw new AdminNotFoundException("Organização não encontrada.");
        // Serialize all integration changes for this organization across Admin processes.
        await subscriptions.GetSubscriptionForUpdateAsync(organizationId, ct);

        if (!integrationId.HasValue)
        {
            return null;
        }

        var existing =
            await integrations.GetIntegrationAsync(integrationId.Value, ct)
            ?? throw new AdminNotFoundException("Integração não encontrada.");
        if (existing.Status == "Archived")
        {
            throw new AdminConflictException("A integração está arquivada; crie uma nova ligação.");
        }

        if (existing.OrganizationId != organizationId)
        {
            throw new AdminConflictException("A integração não pertence à organização.");
        }

        if (existing.Provider != expectedProvider)
        {
            throw new AdminConflictException(wrongProviderMessage);
        }

        return existing;
    }

    private async Task EnsureSingleActiveProviderAsync(
        Guid organizationId,
        Guid? existingId,
        IntegrationProvider provider,
        string conflictMessage,
        CancellationToken ct
    )
    {
        var otherConnections = await integrations.ListIntegrationsByOrganizationAsync(organizationId, ct);
        if (otherConnections.Any(x => x.Id != existingId && x.Provider == provider && x.Status != "Archived"))
        {
            throw new AdminConflictException(conflictMessage);
        }
    }

    private IntegrationSecretProtection RequireSecretProtection()
    {
        return secretProtection
            ?? throw new InvalidOperationException("Integration secret protection is not configured.");
    }

    private async Task<IntegrationConnection> SaveIntegrationConnectionAsync(
        IntegrationConnection? existing,
        Guid organizationId,
        string name,
        IntegrationProvider provider,
        string rawConfig,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        if (existing is not null)
        {
            existing.Reconfigure(name, rawConfig);
            await integrations.UpdateIntegrationConnectionAsync(existing, ct);
            return existing;
        }

        var connection = new IntegrationConnection(
            Guid.NewGuid(),
            organizationId,
            name,
            provider,
            rawConfig,
            now
        );
        await integrations.AddIntegrationConnectionAsync(connection, ct);
        return connection;
    }

    private Task AddIntegrationAuditAsync(
        string actorId,
        string action,
        Guid connectionId,
        string details,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        return audit.AddAuditEntryAsync(
            new CommercialAuditEntry(
                Guid.NewGuid(),
                actorId,
                action,
                "IntegrationConnection",
                connectionId,
                details,
                now
            ),
            ct
        );
    }
}
