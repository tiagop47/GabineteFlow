using System.Security.Claims;
using GabineteFlow.Api.Team;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/auth")]
public sealed class AuthController(
    IAuthenticationService service,
    ClinicContext context,
    IEstablishmentDirectory? directory = null
) : ControllerBase
{
    [HttpGet("csrf")]
    [AllowAnonymous]
    [EmployeeAccess(EmployeeOperation.Session)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public ActionResult<CsrfTokenView> Csrf([FromServices] IAntiforgery antiforgery)
    {
        return Ok(
            new CsrfTokenView(
                antiforgery.GetAndStoreTokens(HttpContext).RequestToken,
                User.FindFirstValue(ClaimTypes.NameIdentifier)
            )
        );
    }

    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting("login")]
    [EmployeeAccess(EmployeeOperation.Session)]
    public async Task<IActionResult> Login(LoginRequest request)
    {
        return await service.LoginAsync(context.ClinicId, request) ? NoContent() : Unauthorized();
    }

    [HttpPost("logout")]
    [Authorize]
    [EmployeeAccess(EmployeeOperation.Session)]
    public async Task<IActionResult> Logout()
    {
        await service.LogoutAsync();
        return NoContent();
    }

    [HttpPost("change-password")]
    [Authorize]
    [EnableRateLimiting("login")]
    [EmployeeAccess(EmployeeOperation.Session)]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request)
    {
        return await service.ChangePasswordAsync(
            User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "",
            request
        )
            ? NoContent()
            : Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "A palavra-passe atual está errada ou a nova não cumpre os requisitos (mínimo 15 caracteres, com uma maiúscula e 3 números).",
                extensions: new Dictionary<string, object?> { ["code"] = "InvalidPasswordChange" }
            );
    }

    [HttpGet("me")]
    [Authorize(Policy = "Clinic")]
    [EmployeeAccess(EmployeeOperation.Session)]
    public async Task<ActionResult<SessionView>> Me(CancellationToken ct)
    {
        return Ok(await service.GetSessionAsync(context, ct));
    }

    [HttpGet("establishments")]
    [Authorize]
    [EmployeeAccess(EmployeeOperation.Session)]
    public async Task<ActionResult<IReadOnlyList<EstablishmentChoice>>> Establishments(CancellationToken ct)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Forbid();
        }

        if (directory is null)
        {
            return StatusCode(503);
        }

        try
        {
            return Ok(await directory.ListAsync(userId, ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return Problem(statusCode: 503, title: "Não foi possível consultar os estabelecimentos.");
        }
    }
}
