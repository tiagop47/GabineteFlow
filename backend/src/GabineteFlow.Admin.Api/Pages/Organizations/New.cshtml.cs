using System.ComponentModel.DataAnnotations;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Enums;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace GabineteFlow.Admin.Api.Pages.Organizations;

public sealed class NewModel(AdminApplicationService applicationService) : PageModel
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

    public void OnGet() { }

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        if (!ModelState.IsValid)
        {
            return Page();
        }

        var actorId = User.Identity?.Name ?? "PlatformOwner";

        try
        {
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

            TempData["Success"] =
                $"Organização '{org.LegalName}' criada com sucesso. O líder gere os gabinetes na aplicação.";
            return Redirect("/admin/organizations");
        }
        catch (Exception ex)
        {
            ModelState.AddModelError(string.Empty, "Erro ao criar organização: " + ex.Message);
            return Page();
        }
    }
}
