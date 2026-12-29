using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Exceptions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace GabineteFlow.Admin.Api.Pages.Credits;

/// <summary>SMS credits of each organization, drawn from the platform's own uSendit account.</summary>
public sealed class IndexModel(ISmsCreditAdministration credits, AdminReadService organizations) : PageModel
{
    public IReadOnlyList<WalletRow> Wallets { get; private set; } = [];
    public IReadOnlyList<SmsLedgerView> Ledger { get; private set; } = [];
    public WalletRow? Selected => Wallets.FirstOrDefault(x => x.OrganizationId == Org);

    [BindProperty(SupportsGet = true)]
    public Guid? Org { get; set; }

    [BindProperty]
    [Range(-1_000_000, 1_000_000)]
    public int Amount { get; set; }

    [BindProperty]
    [StringLength(200)]
    public string Reason { get; set; } = "";

    [BindProperty]
    public Guid RequestId { get; set; }

    private string Actor => User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "PlatformOwner";

    public async Task OnGetAsync(CancellationToken ct)
    {
        // Every company is listed; one that never had credits shows a zero balance.
        var wallets = (await credits.ListAsync(ct)).ToDictionary(x => x.OrganizationId);
        Wallets = (await organizations.ListOrganizationsAsync(ct))
            .Select(x => new WalletRow(
                x.Id,
                x.TradeName ?? x.LegalName,
                wallets.GetValueOrDefault(x.Id)?.Balance ?? 0,
                wallets.GetValueOrDefault(x.Id)?.UpdatedAt
            ))
            .OrderBy(x => x.OrganizationName)
            .ToList();
        if (Selected is null)
        {
            Org = null;
        }

        if (Org is { } organization)
        {
            RequestId = Guid.NewGuid();
            Ledger = await credits.LedgerAsync(organization, 100, ct);
        }
    }

    public async Task<IActionResult> OnPostAdjustAsync(CancellationToken ct)
    {
        if (Org is not { } organization || RequestId == Guid.Empty || !ModelState.IsValid)
        {
            TempData["Error"] = "Escolha a empresa e indique uma quantidade e o motivo.";
            return RedirectToPage(new { org = Org });
        }

        if (await organizations.GetOrganizationAsync(organization, ct) is null)
        {
            return NotFound();
        }

        try
        {
            var balance = await credits.AdjustAsync(Actor, organization, Amount, Reason, RequestId, ct);
            TempData["Success"] = $"Ajuste registado. Saldo após o movimento: {balance} crédito(s).";
        }
        catch (DomainException ex)
        {
            TempData["Error"] = PageErrors.Report(HttpContext, ex, "Não foi possível alterar os créditos.");
        }
        catch (ConflictException ex)
        {
            return new ConflictObjectResult(ex.Message);
        }

        return RedirectToPage(new { org = organization });
    }

    public sealed record WalletRow(
        Guid OrganizationId,
        string OrganizationName,
        int Balance,
        DateTimeOffset? UpdatedAt
    );
}
