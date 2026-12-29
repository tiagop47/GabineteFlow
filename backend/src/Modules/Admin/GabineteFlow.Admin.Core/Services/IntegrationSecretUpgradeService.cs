using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Admin.Core.Services;

/// <summary>Upgrades legacy storage without changing configuration, verification or ownership.</summary>
public sealed class IntegrationSecretUpgradeService(
    AdminDbContext database,
    IntegrationSecretProtection protection
)
{
    public async Task<int> ProtectLegacyAsync(CancellationToken ct)
    {
        var changed = 0;
        var candidates = database
            .IntegrationConnections.AsNoTracking()
            .Where(x =>
                (
                    x.Provider == IntegrationProvider.USendit
                    && !x.EncryptedConfiguration.StartsWith(IntegrationSecretProtection.Prefix)
                )
                || (
                    x.Provider == IntegrationProvider.Xd
                    && !x.EncryptedConfiguration.StartsWith(IntegrationSecretProtection.XdPrefix)
                )
            )
            .Select(x => new
            {
                x.Id,
                x.OrganizationId,
                x.Provider,
                x.EncryptedConfiguration,
            });
        // Buffer before updating, to avoid commands competing with an open PostgreSQL reader.
        foreach (var item in await candidates.ToListAsync(ct))
        {
            if (
                item.Provider == IntegrationProvider.USendit
                    ? IntegrationConfigSerializer.DeserializeUSendit(item.EncryptedConfiguration) is null
                    : IntegrationConfigSerializer.Deserialize(item.EncryptedConfiguration)
                        is not { Host.Length: > 0, User.Length: > 0 }
            )
            {
                continue;
            }

            var encrypted = protection.Protect(
                item.OrganizationId,
                item.EncryptedConfiguration,
                item.Provider
            );
            if (encrypted.Length > 4000)
            {
                throw new InvalidOperationException(
                    "A configuração de integração excede o tamanho permitido após cifragem."
                );
            }

            // Another instance or an administrator may have saved it since our read. Never overwrite that edit.
            changed += await database
                .IntegrationConnections.Where(x =>
                    x.Id == item.Id
                    && x.OrganizationId == item.OrganizationId
                    && x.Provider == item.Provider
                    && x.EncryptedConfiguration == item.EncryptedConfiguration
                )
                .ExecuteUpdateAsync(
                    update => update.SetProperty(x => x.EncryptedConfiguration, encrypted),
                    ct
                );
        }

        return changed;
    }
}
