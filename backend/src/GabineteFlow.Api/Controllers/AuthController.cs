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
public sealed class AuthController(IAuthenticationService service, ClinicContext context) : ControllerBase
{
    [HttpGet("csrf")]
    [AllowAnonymous]
    [EmployeeAccess(EmployeeOperation.Session)]
    public IActionResult Csrf([FromServices] IAntiforgery antiforgery) =>
        Ok(new { token = antiforgery.GetAndStoreTokens(HttpContext).RequestToken });

    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting("login")]
    [EmployeeAccess(EmployeeOperation.Session)]
    public async Task<IActionResult> Login(LoginRequest request) =>
        await service.LoginAsync(context.ClinicId, request) ? NoContent() : Unauthorized();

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
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request) =>
        await service.ChangePasswordAsync(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "", request)
            ? NoContent()
            : Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "A palavra-passe atual está errada ou a nova não cumpre os requisitos (mínimo 12 caracteres, maiúscula, minúscula, número e símbolo)."
            );

    [HttpGet("me")]
    [Authorize(Policy = "Clinic")]
    [EmployeeAccess(EmployeeOperation.Session)]
    public async Task<IActionResult> Me(CancellationToken ct) =>
        Ok(await service.GetSessionAsync(context, ct));

    [HttpGet("establishments")]
    [GabineteFlow.Api.Tenancy.RequireLegacyTenantScope]
    [Authorize]
    [EmployeeAccess(EmployeeOperation.Session)]
    public async Task<IActionResult> Establishments(
        [FromServices] IConfiguration configuration,
        CancellationToken ct
    )
    {
        if (!configuration.GetValue<bool>("Tenancy:Enabled"))
        {
            // Keep the existing clinic policy for legacy sessions, even on this discovery route.
            var authorization = HttpContext.RequestServices.GetRequiredService<IAuthorizationService>();
            if (!(await authorization.AuthorizeAsync(User, HttpContext, "Clinic")).Succeeded)
                return Forbid();
            var session = await service.GetSessionAsync(context, ct);
            return Ok(
                new[]
                {
                    new TenantEstablishmentView(
                        session.ClinicId,
                        Guid.Empty,
                        session.ClinicName,
                        session.ClinicName
                    ),
                }
            );
        }
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId))
            return Forbid();
        var directory = HttpContext.RequestServices.GetService<ITenantEstablishmentDirectory>();
        if (directory is null)
            return StatusCode(503);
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
