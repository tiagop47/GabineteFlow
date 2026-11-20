using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Enums;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Admin.Api.Pages.Organizations;

public sealed class NewModel(
    AdminApplicationService applicationService,
    ClinicAccountService accounts,
    AdminDbContext db
) : PageModel
{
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

    private const string InitialEstablishmentName = "Sede";
    private const string TimeZone = "Europe/Lisbon";

    [BindProperty]
    [Range(1, 100)]
    public int MaxActiveUsers { get; set; } = 3;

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
        if (await db.Organizations.AnyAsync(ct))
            return RedirectToPage("Index");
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
            // The organization and its leader account are created together or not at all.
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var org = await applicationService.CreateOrganizationAsync(
                actorId,
                new CreateOrganizationRequest(
                    LegalName,
                    TradeName,
                    VatNumber,
                    InitialEstablishmentName,
                    TimeZone,
                    MaxActiveUsers
                ),
                ct
            );

            if (EnableCommunicationsModule)
            {
                await applicationService.AssignModuleAsync(
                    actorId,
                    org.Id,
                    new AssignModuleRequest("Communications", ModuleScope.Organization, null),
                    ct
                );
            }

            (LeaderUserName, TemporaryPassword) = await accounts.ProvisionLeaderAsync(
                actorId,
                org.Id,
                LeaderUserName,
                ct
            );
            await transaction.CommitAsync(ct);
            CreatedOrganizationName = org.TradeName ?? org.LegalName;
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
