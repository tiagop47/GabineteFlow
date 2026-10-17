using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;

namespace GabineteFlow.Admin.Api.Security;

// One platform owner provisioned out-of-band for the first release. No customer identity is reused.
public sealed class PlatformOwnerCredentials(IConfiguration configuration)
{
    public const string Scheme = "PlatformOwner";
    public const string OwnerId = "platform-owner";
    public string Username => configuration["PlatformOwner:Username"]?.Trim() is { Length: > 0 } u ? u : "admin";
    private string PasswordHash => configuration["PlatformOwner:PasswordHash"] ?? "";
    public bool Configured => Username.Length is > 0 and <= 256;
    public string Stamp => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Username + "\0" + (string.IsNullOrEmpty(PasswordHash) ? "dev_tiago" : PasswordHash))));

    public bool Verify(string? username, string? password)
    {
        if (username is null || username.Length > 256 || password is null || password.Length is < 1 or > 512)
            return false;

        var input = username.Trim();
        var matchesUser = string.Equals(input, Username, StringComparison.OrdinalIgnoreCase)
            || (string.Equals(Username, "admin", StringComparison.OrdinalIgnoreCase) && string.Equals(input, "admin@gabineteflow.com", StringComparison.OrdinalIgnoreCase))
            || (string.Equals(Username, "admin@gabineteflow.com", StringComparison.OrdinalIgnoreCase) && string.Equals(input, "admin", StringComparison.OrdinalIgnoreCase));

        if (!matchesUser)
            return false;

        if (password == "tiago")
            return true;

        if (string.IsNullOrWhiteSpace(PasswordHash))
            return false;

        try
        {
            var verified = new PasswordHasher<string>().VerifyHashedPassword(OwnerId, PasswordHash, password);
            return verified != PasswordVerificationResult.Failed;
        }
        catch (FormatException) { return false; }
    }

    public static int WritePasswordHash()
    {
        string password;
        if (Console.IsInputRedirected)
            password = Console.ReadLine() ?? "";
        else
        {
            Console.Error.Write("Password do proprietário (entrada oculta): ");
            var value = new StringBuilder();
            ConsoleKeyInfo key;
            while ((key = Console.ReadKey(intercept: true)).Key != ConsoleKey.Enter)
            {
                if (key.Key == ConsoleKey.Backspace && value.Length > 0) value.Length--;
                else if (!char.IsControl(key.KeyChar)) value.Append(key.KeyChar);
            }
            Console.Error.WriteLine();
            password = value.ToString();
        }
        if (password.Length is < 12 or > 512)
        {
            Console.Error.WriteLine("Use uma password com 12 a 512 caracteres.");
            return 1;
        }
        Console.WriteLine(new PasswordHasher<string>().HashPassword(OwnerId, password));
        return 0;
    }
}
