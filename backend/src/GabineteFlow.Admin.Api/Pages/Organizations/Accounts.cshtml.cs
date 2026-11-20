using System.Security.Claims;
using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Exceptions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace GabineteFlow.Admin.Api.Pages.Organizations;

public sealed class AccountsModel(ClinicAccountService accounts, IAdminRepository repository) : PageModel
{
    public string OrganizationName { get; private set; } = "";
    public string DisplayName { get; private set; } = "";
    public IReadOnlyList<ClinicAccountView> Accounts { get; private set; } = [];

    /// <summary>Shown once, in the response of the reset; never stored or redirected through TempData.</summary>
    public string? TemporaryPassword { get; private set; }

    public string? ResetUserName { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid orgId, CancellationToken ct) =>
        await LoadAsync(orgId, ct);

    public async Task<IActionResult> OnPostResetAsync(Guid orgId, string userId, CancellationToken ct)
    {
        try
        {
            var actor = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "PlatformOwner";
            (ResetUserName, TemporaryPassword) = await accounts.ResetPasswordAsync(actor, orgId, userId, ct);
        }
        catch (AdminNotFoundException ex)
        {
            TempData["Error"] = PageErrors.Report(HttpContext, ex, "A conta indicada não está disponível.");
        }
        return await LoadAsync(orgId, ct);
    }

    public async Task<IActionResult> OnPostRenameAsync(Guid orgId, string? displayName, CancellationToken ct)
    {
        try
        {
            var found = await repository.ExecuteInTransactionAsync(
                async () =>
                {
                    await repository.GetSubscriptionForUpdateAsync(orgId, ct);
                    var organization = await repository.GetOrganizationAsync(orgId, ct);
                    if (organization is null)
                        return false;
                    organization.UpdateDetails(organization.LegalName, displayName, organization.VatNumber);
                    await repository.UpdateOrganizationAsync(organization, ct);
                    await repository.AddAuditEntryAsync(
                        new(
                            Guid.NewGuid(),
                            User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "PlatformOwner",
                            "Organization.DisplayNameChanged",
                            "Organization",
                            organization.Id,
                            $"TradeName={organization.TradeName}",
                            DateTimeOffset.UtcNow
                        ),
                        ct
                    );
                    return true;
                },
                ct
            );
            if (!found)
                return NotFound();
            TempData["Success"] = "Nome guardado. Aparece na aplicação ao recarregar a página.";
        }
        catch (AdminDomainException ex)
        {
            TempData["Error"] = PageErrors.Report(
                HttpContext,
                ex,
                "Não foi possível guardar o nome da organização."
            );
        }
        return await LoadAsync(orgId, ct);
    }

    private async Task<IActionResult> LoadAsync(Guid orgId, CancellationToken ct)
    {
        var organization = (await repository.ListOrganizationsAsync(ct)).FirstOrDefault(x => x.Id == orgId);
        if (organization is null)
            return NotFound();
        OrganizationName = organization.TradeName ?? organization.LegalName;
        DisplayName = organization.TradeName ?? "";
        Accounts = await accounts.ListAsync(orgId, ct);
        return Page();
    }
}
