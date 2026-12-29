using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace GabineteFlow.Admin.Api.Pages.Organizations;

public sealed class NewModel(AdminReadService readService, InstallationProvisioningService provisioning)
    : PageModel
{
    private const string InitialEstablishmentName = "Sede";
    private const string TimeZone = "Europe/Lisbon";

    [BindProperty]
    [Required(ErrorMessage = "A razão social é obrigatória.")]
    [StringLength(200, MinimumLength = 2)]
    public string LegalName { get; set; } = string.Empty;

    [BindProperty]
    [StringLength(200)]
    public string? TradeName { get; set; }

    [BindProperty]
    [StringLength(20)]
    public string? VatNumber { get; set; }

    [BindProperty]
    public bool EnableCommunicationsModule { get; set; } = true;

    [BindProperty]
    [Required(ErrorMessage = "Indique o utilizador do líder da empresa.")]
    [StringLength(
        100,
        MinimumLength = 3,
        ErrorMessage = "O utilizador do líder deve ter 3 a 100 caracteres."
    )]
    public string LeaderUserName { get; set; } = string.Empty;

    public string? CreatedOrganizationName { get; private set; }

    /// <summary>Shown once, in the response of the creation; never stored or redirected through TempData.</summary>
    public string? TemporaryPassword { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        if (await readService.HasAnyOrganizationAsync(ct))
        {
            return RedirectToPage("Index");
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        if (!ModelState.IsValid)
        {
            return Page();
        }

        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "PlatformOwner";

        try
        {
            var result = await provisioning.ProvisionAsync(
                actorId,
                new ProvisionOrganizationRequest(
                    LegalName,
                    TradeName,
                    VatNumber,
                    InitialEstablishmentName,
                    TimeZone,
                    EnableCommunicationsModule,
                    LeaderUserName
                ),
                ct
            );
            CreatedOrganizationName = result.DisplayName;
            LeaderUserName = result.LeaderUserName;
            TemporaryPassword = result.TemporaryPassword;
            return Page();
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            ModelState.AddModelError(
                string.Empty,
                PageErrors.Report(HttpContext, ex, "Não foi possível criar a organização.")
            );
            return Page();
        }
    }
}
