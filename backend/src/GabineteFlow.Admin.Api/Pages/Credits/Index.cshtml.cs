using System.ComponentModel.DataAnnotations;
using GabineteFlow.Admin.Core.Credits;
using GabineteFlow.Admin.Domain.Exceptions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace GabineteFlow.Admin.Api.Pages.Credits;

/// <summary>SMS credits of each organization, drawn from the platform's own uSendit account.</summary>
public sealed class IndexModel(SmsCreditService credits) : PageModel
{
    public IReadOnlyList<SmsWalletView> Wallets { get; private set; } = [];
    public IReadOnlyList<SmsLedgerView> Ledger { get; private set; } = [];
    public SmsWalletView? Selected => Wallets.FirstOrDefault(x => x.OrganizationId == Org);

    [BindProperty(SupportsGet = true)]
    public Guid? Org { get; set; }

    [BindProperty, Range(-1_000_000, 1_000_000)]
    public int Amount { get; set; }

    [BindProperty, StringLength(200)]
    public string Reason { get; set; } = "";

    private string Actor => User.Identity?.Name ?? "PlatformOwner";

    public async Task OnGetAsync(CancellationToken ct)
    {
        Wallets = await credits.ListAsync(ct);
        if (Selected is null)
            Org = null;
        if (Org is { } organization)
            Ledger = await credits.LedgerAsync(organization, 100, ct);
    }

    public async Task<IActionResult> OnPostAdjustAsync(CancellationToken ct)
    {
        if (Org is not { } organization || !ModelState.IsValid)
        {
            TempData["Error"] = "Escolha a empresa e indique uma quantidade e o motivo.";
            return RedirectToPage(new { org = Org });
        }
        try
        {
            var balance = await credits.AdjustAsync(Actor, organization, Amount, Reason, ct);
            TempData["Success"] = $"Saldo atualizado: {balance} crédito(s).";
        }
        catch (AdminDomainException ex)
        {
            TempData["Error"] = ex.Message;
        }
        return RedirectToPage(new { org = organization });
    }
}
