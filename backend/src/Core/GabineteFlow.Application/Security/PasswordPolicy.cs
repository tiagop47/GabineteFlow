using System.Security.Cryptography;

namespace GabineteFlow.Application.Security;

/// <summary>Rules shared by the clinic API and the platform admin for passwords someone else sets.</summary>
public static class PasswordPolicy
{
    /// <summary>Marks accounts whose password was set by someone else: the owner must choose their own before using the API.</summary>
    public const string MustChangeClaim = "must_change_password";

    public const int MinimumLength = 15;
    public const int MaximumLength = 512;
    public const int MinimumDigits = 3;

    /// <summary>Random temporary password that satisfies the rules (length, upper, digits).</summary>
    public static string GenerateTemporary()
    {
        return "Gf!" + Convert.ToHexString(RandomNumberGenerator.GetBytes(10)) + "a429";
    }

    /// <summary>The rule the clinic accounts enforce through Identity, applied to platform administrators too.</summary>
    public static bool IsStrong(string? password)
    {
        return password is { Length: >= MinimumLength and <= MaximumLength }
            && password.Any(char.IsUpper)
            && password.Count(char.IsDigit) >= MinimumDigits;
    }
}
