using System.Security.Claims;
using GabineteFlow.Admin.Api.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace GabineteFlow.Admin.Api.Pages;

[AllowAnonymous]
public sealed class LoginModel(PlatformOwnerCredentials credentials) : PageModel
{
    [BindProperty]
    public string? Username { get; set; }

    [BindProperty]
    public string? Password { get; set; }

    public string? ReturnUrl { get; set; }

    public IActionResult OnGet(string? returnUrl = null)
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return Redirect("/admin/organizations");
        }

        ReturnUrl = returnUrl;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string? returnUrl = null)
    {
        ReturnUrl = returnUrl;

        if (string.IsNullOrWhiteSpace(Username) || string.IsNullOrWhiteSpace(Password))
        {
            ModelState.AddModelError(string.Empty, "Preencha o utilizador e a palavra-passe.");
            return Page();
        }

        if (!credentials.Verify(Username, Password))
        {
            ModelState.AddModelError(string.Empty, "Credenciais administrativas inválidas.");
            return Page();
        }

        var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, PlatformOwnerCredentials.OwnerId),
                new Claim(ClaimTypes.Name, credentials.Username),
                new Claim(ClaimTypes.Role, PlatformOwnerCredentials.Scheme),
                new Claim("owner_stamp", credentials.Stamp),
            ],
            PlatformOwnerCredentials.Scheme
        );

        await HttpContext.SignInAsync(
            PlatformOwnerCredentials.Scheme,
            new ClaimsPrincipal(identity),
            new AuthenticationProperties
            {
                IsPersistent = false,
                AllowRefresh = false,
                ExpiresUtc = DateTimeOffset.UtcNow.AddHours(2)
            }
        );

        if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
        {
            return Redirect(returnUrl);
        }

        return Redirect("/admin/organizations");
    }
}
