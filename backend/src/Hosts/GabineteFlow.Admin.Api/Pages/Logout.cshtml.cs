using GabineteFlow.Admin.Core.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace GabineteFlow.Admin.Api.Pages;

[ValidateAntiForgeryToken]
public sealed class LogoutModel : PageModel
{
    public async Task<IActionResult> OnPostAsync()
    {
        await HttpContext.SignOutAsync(PlatformOwnerCredentials.Scheme);
        Response.Cookies.Delete("__Host-GabineteFlow-Admin");
        Response.Cookies.Delete("__Host-GabineteFlow-Admin-CSRF");
        return Redirect("/admin/login");
    }
}
