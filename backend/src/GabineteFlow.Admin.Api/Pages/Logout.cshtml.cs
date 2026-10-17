using GabineteFlow.Admin.Api.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace GabineteFlow.Admin.Api.Pages;

public sealed class LogoutModel : PageModel
{
    public async Task<IActionResult> OnPostAsync()
    {
        await HttpContext.SignOutAsync(PlatformOwnerCredentials.Scheme);
        return Redirect("/admin/login");
    }

    public async Task<IActionResult> OnGetAsync()
    {
        await HttpContext.SignOutAsync(PlatformOwnerCredentials.Scheme);
        return Redirect("/admin/login");
    }
}
