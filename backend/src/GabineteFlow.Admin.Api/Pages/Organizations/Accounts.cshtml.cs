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
            TempData["Error"] = ex.Message;
        }
        return await LoadAsync(orgId, ct);
    }

    private async Task<IActionResult> LoadAsync(Guid orgId, CancellationToken ct)
    {
        var organization = (await repository.ListOrganizationsAsync(ct)).FirstOrDefault(x => x.Id == orgId);
        if (organization is null)
            return NotFound();
        OrganizationName = organization.TradeName ?? organization.LegalName;
        Accounts = await accounts.ListAsync(orgId, ct);
        return Page();
    }
}
