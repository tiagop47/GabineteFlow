using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Api.Tenancy;

public interface ILegacyClinicOrganizationResolver
{
    Task<Guid> ResolveAsync(Guid clinicId, CancellationToken ct);
}

public sealed class LegacyClinicOrganizationResolver(ApplicationDbContext db, TenantDataScope scope)
    : ILegacyClinicOrganizationResolver
{
    public async Task<Guid> ResolveAsync(Guid clinicId, CancellationToken ct)
    {
        using var system = scope.BeginSystem();
        return await db
            .ClinicOrganizations.AsNoTracking()
            .Where(x => x.ClinicId == clinicId)
            .Select(x => x.OrganizationId)
            .SingleOrDefaultAsync(ct);
    }
}
