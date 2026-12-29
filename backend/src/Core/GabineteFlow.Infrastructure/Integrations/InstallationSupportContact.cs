using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Integrations;

/// <summary>Reads the support contact the platform owner set in the Admin for the session's company.</summary>
public sealed class InstallationSupportContact(AdminDbContext? admin = null) : IInstallationSupportContact
{
    public async Task<SupportContactView?> GetAsync(Guid organizationId, CancellationToken ct)
    {
        if (admin is null)
        {
            return null;
        }

        // Filtered by the session's company and only in a single-company installation, like the access decision.
        var companies = await admin
            .Organizations.AsNoTracking()
            .Select(x => new
            {
                x.Id,
                Contact = x.SupportDisplayName == null
                    ? null
                    : new SupportContactView(
                        x.SupportDisplayName,
                        x.SupportPhone,
                        x.SupportWhatsApp,
                        x.SupportEmail,
                        x.SupportSchedule
                    ),
            })
            .Take(2)
            .ToListAsync(ct);
        return companies is [var company] && company.Id == organizationId ? company.Contact : null;
    }
}
