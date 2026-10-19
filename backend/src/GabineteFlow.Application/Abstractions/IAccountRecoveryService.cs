using System.ComponentModel.DataAnnotations;

namespace GabineteFlow.Application.Abstractions;

public sealed record ForgotPasswordRequest([Required, EmailAddress, MaxLength(254)] string Email);

public sealed record ResetPasswordRequest(
    [Required, MaxLength(450)] string UserId,
    [Required, MaxLength(8192)] string Token,
    [Required, MinLength(12), MaxLength(512)] string NewPassword
);

public enum AccountResetStatus
{
    Success,
    InvalidToken,
    UserNotFound,
    PasswordRequirementsFailed,
}

public sealed record AccountResetResult(AccountResetStatus Status, string? Message = null)
{
    public bool Succeeded => Status == AccountResetStatus.Success;

    public static AccountResetResult Success() => new(AccountResetStatus.Success);

    public static AccountResetResult Invalid(string message) => new(AccountResetStatus.InvalidToken, message);
}

public interface IAccountRecoveryService
{
    Task<AccountResetResult> ResetPasswordAsync(ResetPasswordRequest request, CancellationToken ct);
}
