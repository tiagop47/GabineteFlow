using GabineteFlow.Application.Abstractions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/auth")]
[AllowAnonymous]
[EnableRateLimiting("password-recovery")]
public sealed class PasswordRecoveryController(IAccountRecoveryService recovery) : ControllerBase
{
    [HttpPost("forgot-password")]
    public IActionResult Forgot(ForgotPasswordRequest request) =>
        StatusCode(
            StatusCodes.Status503ServiceUnavailable,
            new
            {
                code = "password_recovery_unavailable",
                message = "A recuperação por email ainda não está disponível. Contacte o responsável pelo acesso. Nenhuma mensagem foi enviada.",
            }
        );

    [HttpPost("reset-password")]
    public async Task<IActionResult> Reset(ResetPasswordRequest request, CancellationToken ct)
    {
        var result = await recovery.ResetPasswordAsync(request, ct);
        if (!result.Succeeded)
        {
            return BadRequest(
                new
                {
                    code = "invalid_password_reset",
                    message = "A ligação é inválida ou expirou, ou a palavra-passe não cumpre os requisitos de segurança.",
                }
            );
        }

        return NoContent();
    }
}
