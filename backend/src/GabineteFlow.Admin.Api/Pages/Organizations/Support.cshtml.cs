using System.Security.Claims;
using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Exceptions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Admin.Api.Pages.Organizations;

/// <summary>The platform's support contact for this installation's company, shown in the app to whoever manages it.</summary>
public sealed class SupportModel(IAdminRepository repository, TimeProvider clock) : PageModel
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
            var found = await repository.ExecuteInTransactionAsync(
                async () =>
                {
                    var company = InstallationCompany.Resolve(await repository.ListOrganizationsAsync(ct));
                    if (company is null)
                        return false;
                    // Same lock as the other company edits, so two saves never interleave.
                    await repository.GetSubscriptionForUpdateAsync(company.Id, ct);
                    var organization =
                        await repository.GetOrganizationAsync(company.Id, ct)
                        ?? throw new AdminNotFoundException();
                    if (organization.Version != Version)
                        throw new AdminConflictException(
                            "A empresa foi alterada entretanto. Recarregue a página e repita."
                        );
                    organization.UpdateSupportContact(DisplayName, Phone, WhatsApp, Email, Schedule);
                    await repository.UpdateOrganizationAsync(organization, ct);
                    // Flags only: the contact itself stays out of the audit trail.
                    await repository.AddAuditEntryAsync(
                        new(
                            Guid.NewGuid(),
                            actor,
                            "Organization.SupportContactUpdated",
                            "Organization",
                            organization.Id,
                            $"Configured={organization.SupportDisplayName is not null};"
                                + $"Phone={organization.SupportPhone is not null};"
                                + $"WhatsApp={organization.SupportWhatsApp is not null};"
                                + $"Email={organization.SupportEmail is not null};"
                                + $"Schedule={organization.SupportSchedule is not null}",
                            clock.GetUtcNow()
                        ),
                        ct
                    );
                    return true;
                },
                ct
            );
            if (!found)
                return NotFound();
        }
        catch (Exception ex) when (ex is AdminConflictException or DbUpdateConcurrencyException)
        {
            // Show what is saved now instead of the typed values, so nothing is overwritten unseen.
            Response.StatusCode = StatusCodes.Status409Conflict;
            Error = ex is AdminConflictException conflict
                ? conflict.Message
                : "A empresa foi alterada entretanto. Recarregue a página e repita.";
            // The rejected values are still tracked: reload them so the form shows what is saved.
            if (ex is DbUpdateConcurrencyException concurrency)
                foreach (var entry in concurrency.Entries)
                    await entry.ReloadAsync(ct);
            await LoadAsync(ct);
            return Page();
        }
        catch (AdminDomainException ex)
        {
            Response.StatusCode = StatusCodes.Status400BadRequest;
            Error = ex.Message;
            await LoadAsync(ct, keepInput: true);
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
        var company = InstallationCompany.Resolve(await repository.ListOrganizationsAsync(ct));
        var organization = company is null ? null : await repository.GetOrganizationAsync(company.Id, ct);
        HasCompany = organization is not null;
        if (organization is null)
            return;
        Configured = organization.SupportDisplayName is not null;
        // After a validation error keep what was typed, and the submitted version, so it can be corrected.
        if (keepInput)
            return;
        Version = organization.Version;
        DisplayName = organization.SupportDisplayName;
        Phone = organization.SupportPhone;
        WhatsApp = organization.SupportWhatsApp;
        Email = organization.SupportEmail;
        Schedule = organization.SupportSchedule;
    }
}
