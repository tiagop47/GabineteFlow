using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Communications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Infrastructure.Integrations;

/// <summary>
///     Reads the active organization's encrypted Resend account from the Admin tables.
///     Singleton like the gateways that consume it: each call opens its own scope so Admin edits take
///     effect on the next send without an API restart. Null means "no stored account" and the platform
///     Resend:* configuration applies; a stored row that cannot be decrypted or validated throws so the
///     platform credentials are never substituted for a broken account.
/// </summary>
public sealed class StoredEmailAccountSource(
    IServiceScopeFactory scopeFactory,
    IntegrationSecretProtection? secretProtection = null
) : IEmailAccountSource
{
    public async Task<EmailAccount?> LoadAsync(Guid organizationId, CancellationToken ct)
    {
        if (organizationId == Guid.Empty)
        {
            return null;
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        var database = scope.ServiceProvider.GetService<AdminDbContext>();
        if (database is null)
        {
            return null;
        }

        var raw = await database
            .IntegrationConnections.AsNoTracking()
            .Where(x =>
                x.OrganizationId == organizationId
                && x.Provider == IntegrationProvider.Resend
                && x.Status != "Archived"
            )
            .OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.Id)
            .Select(x => x.EncryptedConfiguration)
            .FirstOrDefaultAsync(ct);
        if (raw is null)
        {
            return null;
        }

        var account = IntegrationConfigSerializer.DeserializeResend(raw, organizationId, secretProtection);
        if (
            account is null
            || string.IsNullOrWhiteSpace(account.ApiKey)
            || string.IsNullOrWhiteSpace(account.FromEmail)
        )
        {
            throw new InvalidOperationException(
                "A configuração Resend guardada da organização está ilegível ou incompleta."
            );
        }

        return new EmailAccount(
            account.ApiKey.Trim(),
            account.FromEmail.Trim(),
            string.IsNullOrWhiteSpace(account.FromName) ? null : account.FromName.Trim(),
            string.IsNullOrWhiteSpace(account.ReplyTo) ? null : account.ReplyTo.Trim(),
            string.IsNullOrWhiteSpace(account.BaseUrl) ? null : account.BaseUrl.Trim(),
            string.IsNullOrWhiteSpace(account.WebhookSigningSecret)
                ? null
                : account.WebhookSigningSecret.Trim()
        );
    }
}

/// <summary>
///     Every active stored Resend account with its webhook signing secret, decrypted per
///     organization, so the shared webhook route authenticates callbacks of every per-organization
///     account scoped to the organization that owns it. An account whose stored configuration cannot
///     be read still counts as a stored account (null secret): the platform secret must never
///     authorize its rows.
/// </summary>
public sealed class StoredEmailWebhookSecrets(
    IServiceScopeFactory scopeFactory,
    IntegrationSecretProtection? secretProtection = null
) : IResendWebhookSecrets
{
    public async Task<IReadOnlyList<ResendWebhookSecret>> LoadAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var database = scope.ServiceProvider.GetService<AdminDbContext>();
        if (database is null)
        {
            return [];
        }

        var rows = await database
            .IntegrationConnections.AsNoTracking()
            .Where(x => x.Provider == IntegrationProvider.Resend && x.Status != "Archived")
            .Select(x => new { x.OrganizationId, x.EncryptedConfiguration })
            .ToListAsync(ct);

        var secrets = new List<ResendWebhookSecret>();
        foreach (var row in rows)
        {
            ResendConnectionConfig? account;
            try
            {
                account = IntegrationConfigSerializer.DeserializeResend(
                    row.EncryptedConfiguration,
                    row.OrganizationId,
                    secretProtection
                );
            }
            catch (InvalidOperationException)
            {
                account = null;
            }

            secrets.Add(
                new ResendWebhookSecret(
                    row.OrganizationId,
                    string.IsNullOrWhiteSpace(account?.WebhookSigningSecret)
                        ? null
                        : account.WebhookSigningSecret.Trim()
                )
            );
        }

        return secrets;
    }
}
