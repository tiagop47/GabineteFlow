using System.Security.Cryptography;
using System.Text;
using GabineteFlow.Application.Abstractions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;

namespace GabineteFlow.Infrastructure.Security;

/// <summary>
///     Persists the HMAC key used for XD customer sync plan tokens inside the shared DataProtection
///     key directory (protected by DataProtection) so preview/confirm tokens survive restarts and
///     multi-instance routing.
/// </summary>
public sealed class PersistedXdSyncPlanKeyProvider(
    IDataProtectionProvider protection,
    IConfiguration configuration,
    string defaultKeyDirectory
) : IXdSyncPlanKeyProvider
{
    private const string ProtectorPurpose = "GabineteFlow.XdSyncPlanKey.v1";
    private const string FileName = "xd-sync-plan.key";
    private readonly Lock sync = new();
    private byte[]? cached;

    public byte[] GetKey()
    {
        if (cached is { } key)
        {
            return key;
        }

        lock (sync)
        {
            if (cached is { } existing)
            {
                return existing;
            }

            cached = LoadOrCreateKey();
            return cached;
        }
    }

    private byte[] LoadOrCreateKey()
    {
        if (configuration["XdSync:PlanKey"] is { Length: >= 16 } configured)
        {
            return SHA256.HashData(Encoding.UTF8.GetBytes(configured));
        }

        var directory = configuration["DataProtection:Path"] is { Length: > 0 } configuredPath
            ? configuredPath
            : defaultKeyDirectory;
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, FileName);
        var protector = protection.CreateProtector(ProtectorPurpose);

        if (TryReadProtectedKey(path, protector) is { } loaded)
        {
            return loaded;
        }

        var fresh = RandomNumberGenerator.GetBytes(32);
        var protectedBytes = protector.Protect(fresh);
        try
        {
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            stream.Write(protectedBytes);
            stream.Flush(true);
            return fresh;
        }
        catch (IOException)
        {
            // Another instance created the key concurrently; read the winner so all nodes agree.
            if (TryReadProtectedKey(path, protector) is { } winner)
            {
                return winner;
            }

            throw;
        }
    }

    private static byte[]? TryReadProtectedKey(string path, IDataProtector protector)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        var raw = File.ReadAllBytes(path);
        if (raw.Length == 0)
        {
            return null;
        }

        var key = protector.Unprotect(raw);
        return key.Length >= 32 ? key : null;
    }
}
