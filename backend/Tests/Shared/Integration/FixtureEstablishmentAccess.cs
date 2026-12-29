using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Commercial;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Tests.Integration;

// Controller/business tests supply access separately; installation tests exercise the real Admin provider.
internal sealed class FixtureEstablishmentAccess(
    ApplicationDbContext db,
    UserManager<AppUser> users,
    Guid clinic
) : IEstablishmentAccessService, IEstablishmentDirectory, IOrganizationModules
{
    public async Task<IReadOnlyList<EstablishmentExecutionContext>> ResolveAllAsync(
        string userId,
        CancellationToken ct
    )
    {
        var result = await ResolveContextAsync(userId, clinic, ct);
        return result.Context is { } context ? [context] : [];
    }

    public async Task<EstablishmentAccessResult> ResolveContextAsync(
        string userId,
        Guid? establishmentId,
        CancellationToken ct
    )
    {
        var user = await users.FindByIdAsync(userId);
        if (
            user is null
            || user.ClinicId != clinic
            || (establishmentId is { } selected && selected != clinic)
        )
        {
            return new EstablishmentAccessResult(EstablishmentAccessStatus.Forbidden);
        }

        var company = await db
            .ClinicOrganizations.Where(x => x.ClinicId == clinic)
            .Select(x => x.OrganizationId)
            .SingleOrDefaultAsync(ct);
        if (company == Guid.Empty)
        {
            return new EstablishmentAccessResult(EstablishmentAccessStatus.Forbidden);
        }

        var roles = await users.GetRolesAsync(user);
        return new EstablishmentAccessResult(
            EstablishmentAccessStatus.Authorized,
            new EstablishmentExecutionContext(
                company,
                clinic,
                userId,
                roles.Single(),
                ModuleCatalog.All.Select(x => x.Code).ToHashSet(),
                "Member"
            )
        );
    }

    public async Task<IReadOnlyList<EstablishmentChoice>> ListAsync(string userId, CancellationToken ct)
    {
        var result = await ResolveContextAsync(userId, null, ct);
        return result.Context is { } context
            ? [new EstablishmentChoice(clinic, context.OrganizationId, "Empresa de teste", "Gabinete")]
            : [];
    }

    public Task<bool> HasModuleAsync(Guid organizationId, string module, CancellationToken ct)
    {
        return Task.FromResult(ModuleCatalog.Find(module) is not null);
    }
}
