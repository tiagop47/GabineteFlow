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
                x.Provider == IntegrationProvider.USendit
                && !x.EncryptedConfiguration.StartsWith(IntegrationSecretProtection.Prefix)
            )
            .Select(x => new
            {
                x.Id,
                x.OrganizationId,
                x.EncryptedConfiguration,
            });
        // Buffer before updating, to avoid commands competing with an open PostgreSQL reader.
        foreach (var item in await candidates.ToListAsync(ct))
        {
            if (IntegrationConfigSerializer.DeserializeUSendit(item.EncryptedConfiguration) is null)
                continue;
            var encrypted = protection.Protect(item.OrganizationId, item.EncryptedConfiguration);
            if (encrypted.Length > 4000)
                throw new InvalidOperationException(
                    "A configuração uSendit excede o tamanho permitido após cifragem."
                );
            // Another instance or an administrator may have saved it since our read. Never overwrite that edit.
            changed += await database
                .IntegrationConnections.Where(x =>
                    x.Id == item.Id && x.EncryptedConfiguration == item.EncryptedConfiguration
                )
                .ExecuteUpdateAsync(
                    update => update.SetProperty(x => x.EncryptedConfiguration, encrypted),
                    ct
                );
        }
        return changed;
    }
}
