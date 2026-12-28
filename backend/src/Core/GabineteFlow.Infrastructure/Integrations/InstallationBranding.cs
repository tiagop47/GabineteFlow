using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Application.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Infrastructure.Integrations;

/// <summary>The one public fact about the installation: the name the clinic chose to show.</summary>
public sealed class InstallationBranding(IServiceProvider services) : IInstallationBranding
{
    public async Task<string?> GetNameAsync(CancellationToken ct)
    {
        var admin = services.GetService<AdminDbContext>();
        if (admin is null)
            return null;
        var names = await admin
            .Organizations.AsNoTracking()
            .Select(x => x.TradeName ?? x.LegalName)
            .Take(2)
            .ToListAsync(ct);
        // An installation with several companies has no single name to show before login.
        return names.Count == 1 ? names[0] : null;
    }
}
