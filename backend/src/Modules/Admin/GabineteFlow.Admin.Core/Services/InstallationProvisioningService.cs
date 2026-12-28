using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Enums;

namespace GabineteFlow.Admin.Core.Services;

/// <summary>Atomic onboarding of the installation's company, optional Communications module and initial leader.</summary>
public sealed class InstallationProvisioningService(
    AdminDbContext db,
    AdminApplicationService applicationService,
    ClinicAccountService accounts
)
{
    public async Task<ProvisionedOrganizationView> ProvisionAsync(
        string actorId,
        ProvisionOrganizationRequest request,
        CancellationToken ct
    )
    {
        // The organization and its leader account are created together or not at all.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var org = await applicationService.CreateOrganizationAsync(
            actorId,
            new CreateOrganizationRequest(
                request.LegalName,
                request.TradeName,
                request.VatNumber,
                request.InitialEstablishmentName,
                request.TimeZone
            ),
            ct
        );

        if (request.EnableCommunicationsModule)
        {
            await applicationService.AssignModuleAsync(
                actorId,
                org.Id,
                new AssignModuleRequest("Communications", ModuleScope.Organization, null),
                ct
            );
        }

        var (leaderUserName, temporaryPassword) = await accounts.ProvisionLeaderAsync(
            actorId,
            org.Id,
            request.LeaderUserName,
            ct
        );
        await transaction.CommitAsync(ct);
        return new ProvisionedOrganizationView(
            org.Id,
            org.TradeName ?? org.LegalName,
            leaderUserName,
            temporaryPassword
        );
    }
}
