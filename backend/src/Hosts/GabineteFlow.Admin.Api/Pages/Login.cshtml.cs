using GabineteFlow.Admin.Core.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;

namespace GabineteFlow.Admin.Api.Pages;

[AllowAnonymous]
[EnableRateLimiting("admin-login")]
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
            return Redirect("/admin/metrics");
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

        var account = await credentials.AuthenticateAsync(Username, Password, HttpContext.RequestAborted);
        if (account is null)
        {
            ModelState.AddModelError(string.Empty, "Credenciais administrativas inválidas.");
            return Page();
        }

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

        if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
        {
            return Redirect(returnUrl);
        }

        return Redirect("/admin/metrics");
    }
}
