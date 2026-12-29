using System.Security.Claims;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Exceptions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace GabineteFlow.Admin.Api.Pages.Organizations;

/// <summary>The platform's support contact for this installation's company, shown in the app to whoever manages it.</summary>
public sealed class SupportModel(AdminReadService readService, AdminApplicationService applicationService)
    : PageModel
{
    [BindProperty]
    public int Version { get; set; }

    [BindProperty]
    public string? DisplayName { get; set; }

    [BindProperty]
    public string? Phone { get; set; }

    [BindProperty]
    public string? WhatsApp { get; set; }

    [BindProperty]
    public string? Email { get; set; }

    [BindProperty]
    public string? Schedule { get; set; }

    public bool HasCompany { get; private set; }
    public bool Configured { get; private set; }
    public string? Error { get; private set; }
    public string? Saved { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        await LoadAsync(ct);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "PlatformOwner";
        try
        {
            var found = await applicationService.UpdateInstallationSupportContactAsync(
                actor,
                new UpdateSupportContactRequest(Version, DisplayName, Phone, WhatsApp, Email, Schedule),
                ct
            );
            if (!found)
            {
                return NotFound();
            }
        }
        catch (AdminConflictException conflict)
        {
            // Show what is saved now instead of the typed values, so nothing is overwritten unseen.
            Response.StatusCode = StatusCodes.Status409Conflict;
            Error = conflict.Message;
            await LoadAsync(ct);
            return Page();
        }
        catch (AdminDomainException ex)
        {
            Response.StatusCode = StatusCodes.Status400BadRequest;
            Error = ex.Message;
            await LoadAsync(ct, true);
            return Page();
        }

        await LoadAsync(ct);
        Saved = Configured
            ? "Contacto guardado. Aparece na aplicação ao líder e aos responsáveis no próximo carregamento."
            : "Contacto removido. A entrada «Precisa de ajuda?» deixa de aparecer na aplicação.";
        return Page();
    }

    private async Task LoadAsync(CancellationToken ct, bool keepInput = false)
    {
        var contact = await readService.GetInstallationSupportContactAsync(ct);
        HasCompany = contact is not null;
        if (contact is null)
        {
            return;
        }

        Configured = contact.Configured;
        // After a validation error keep what was typed, and the submitted version, so it can be corrected.
        if (keepInput)
        {
            return;
        }

        Version = contact.Version;
        DisplayName = contact.DisplayName;
        Phone = contact.Phone;
        WhatsApp = contact.WhatsApp;
        Email = contact.Email;
        Schedule = contact.Schedule;
    }
}
