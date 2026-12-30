using System.Security.Cryptography;
using GabineteFlow.Domain.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;

namespace GabineteFlow.Infrastructure.Security;

public static class AppointmentConfirmationConfiguration
{
    public static AppointmentConfirmationOptions Load(
        IConfiguration configuration,
        IDataProtectionProvider protection,
        string defaultKeyDirectory
    )
    {
        var secret = FirstConfigured("AppointmentConfirmation:SigningKey", "Jwt:Key", "Auth:SigningKey");
        var key = secret is not null
            ? AppointmentConfirmationToken.DeriveKey(secret)
            : LoadOrCreateKey(protection, FirstConfigured("DataProtection:Path") ?? defaultKeyDirectory);

        var address = FirstConfigured("AppointmentConfirmation:PublicOrigin", "PatientPortal:PublicOrigin");
        if (
            !Uri.TryCreate(address, UriKind.Absolute, out var origin)
            || (
                origin.Scheme != Uri.UriSchemeHttps
                && !(origin.IsLoopback && origin.Scheme == Uri.UriSchemeHttp)
            )
            || origin.PathAndQuery != "/"
            || origin.UserInfo.Length != 0
            || origin.Fragment.Length != 0
        )
            origin = null;
        return new(key, origin);

        string? FirstConfigured(params string[] names) =>
            names
                .Select(name => configuration[name])
                .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
    }

    // Cookie-only installations have no JWT secret. Keep a separate protected key in the shared key ring
    // directory so links outlive a restart or a change of API instance.
    private static byte[] LoadOrCreateKey(IDataProtectionProvider protection, string directory)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "appointment-confirmation.key");
        var protector = protection.CreateProtector("GabineteFlow.AppointmentConfirmationKey.v1");
        if (!File.Exists(path))
        {
            var temporary = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllBytes(temporary, protector.Protect(RandomNumberGenerator.GetBytes(32)));
                File.Move(temporary, path);
            }
            catch (IOException) when (File.Exists(path))
            {
                // Another instance published its key first.
            }
            finally
            {
                File.Delete(temporary);
            }
        }

        return protector.Unprotect(File.ReadAllBytes(path));
    }
}
