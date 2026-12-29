using System.Security.Claims;
using GabineteFlow.Admin.Core.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace GabineteFlow.Admin.Api.Pages.Account;

public sealed class IndexModel(PlatformOwnerCredentials credentials) : PageModel
{
    [BindProperty]
    public string? CurrentPassword { get; set; }

    [BindProperty]
    public string? NewPassword { get; set; }

    [BindProperty]
    public string? ConfirmPassword { get; set; }

    public void OnGet() { }

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        if (NewPassword != ConfirmPassword)
        {
            ModelState.AddModelError(string.Empty, "A confirmação não coincide com a nova palavra-passe.");
            return Page();
        }

        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id))
        {
            return Forbid();
        }

        var account = await credentials.ChangePasswordAsync(id, CurrentPassword, NewPassword, ct);
        if (account is null)
        {
            ModelState.AddModelError(
                string.Empty,
                "A palavra-passe atual está errada ou a nova não cumpre os requisitos: 15 a 512 caracteres, com uma maiúscula e 3 números, e diferente da atual."
            );
            return Page();
        }

        // The stamp changed: replace this session's cookie, every other session is now rejected.
        await HttpContext.SignInAsync(
            PlatformOwnerCredentials.Scheme,
            PlatformOwnerCredentials.Principal(account),
            new AuthenticationProperties
            {
                IsPersistent = false,
                AllowRefresh = false,
                ExpiresUtc = DateTimeOffset.UtcNow.AddHours(2),
            }
        );
        TempData["Success"] = "Palavra-passe alterada. As outras sessões foram terminadas.";
        return Redirect("/admin/account");
    }
}
