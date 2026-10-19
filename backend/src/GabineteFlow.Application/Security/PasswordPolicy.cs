using System.Security.Cryptography;

namespace GabineteFlow.Application.Security;

/// <summary>Rules shared by the clinic API and the platform admin for passwords someone else sets.</summary>
public static class PasswordPolicy
{
    /// <summary>Marks accounts whose password was set by someone else: the owner must choose their own before using the API.</summary>
    public const string MustChangeClaim = "must_change_password";

    public const int MinimumLength = 12;
    public const int MaximumLength = 512;

    /// <summary>Random temporary password that satisfies the Identity rules (length, upper, lower, digit, symbol).</summary>
    public static string GenerateTemporary() =>
        "Gf!" + Convert.ToHexString(RandomNumberGenerator.GetBytes(10)) + "a9";

    /// <summary>The rule the clinic accounts enforce through Identity, applied to platform administrators too.</summary>
    public static bool IsStrong(string? password) =>
        password is { Length: >= MinimumLength and <= MaximumLength }
        && password.Any(char.IsUpper)
        && password.Any(char.IsLower)
        && password.Any(char.IsDigit)
        && password.Any(c => !char.IsLetterOrDigit(c));
}
