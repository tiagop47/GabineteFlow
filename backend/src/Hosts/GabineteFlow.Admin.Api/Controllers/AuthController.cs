using System.Security.Claims;
using GabineteFlow.Admin.Core.Security;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace GabineteFlow.Admin.Api.Controllers;

[ApiController]
[Route("admin/api/auth")]
public sealed class AuthController(PlatformOwnerCredentials credentials) : ControllerBase
{
    [HttpGet("csrf")]
    [AllowAnonymous]
    public IActionResult Csrf([FromServices] IAntiforgery antiforgery)
    {
        return Ok(new { token = antiforgery.GetAndStoreTokens(HttpContext).RequestToken });
    }

    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting("admin-login")]
    public async Task<IActionResult> Login(LoginRequest request)
    {
        var account = await credentials.AuthenticateAsync(
            request.Username,
            request.Password,
            HttpContext.RequestAborted
        );
        if (account is null)
        {
            return Unauthorized();
        }

        var identity = new ClaimsIdentity(
            new[]
            {
                new Claim(ClaimTypes.NameIdentifier, account.Id.ToString()),
                new Claim(ClaimTypes.Name, account.Username),
                new Claim(ClaimTypes.Role, PlatformOwnerCredentials.Scheme),
                new Claim("owner_stamp", PlatformOwnerCredentials.Stamp(account)),
            },
            PlatformOwnerCredentials.Scheme
        );
        await HttpContext.SignInAsync(
            PlatformOwnerCredentials.Scheme,
            new ClaimsPrincipal(identity),
            new AuthenticationProperties { IsPersistent = false, AllowRefresh = false }
        );
        return NoContent();
    }

    [HttpGet("me")]
    [Authorize(Policy = PlatformOwnerCredentials.Scheme)]
    public IActionResult Me()
    {
        return Ok(new { id = User.FindFirstValue(ClaimTypes.NameIdentifier), name = User.Identity!.Name });
    }

    [HttpPost("logout")]
    [Authorize(Policy = PlatformOwnerCredentials.Scheme)]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(PlatformOwnerCredentials.Scheme);
        return NoContent();
    }

    public sealed record LoginRequest(string? Username, string? Password);
}
