using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace GabineteFlow.Communications;

internal static class RestoredSmsPlanning
{
    public const string Reason = "Planeamento SMS bloqueado: janela abrangida pelo restauro.";

    public static bool Blocks(IConfiguration? configuration, DateTimeOffset windowStart)
    {
        var value = configuration?["GF_SMS_RESTORE_BLOCK_THROUGH"];
        if (string.IsNullOrEmpty(value))
            return false;
        // Missing backup timestamps require a conservative interval; malformed holds fail closed.
        return !DateTimeOffset.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal,
                out var through
            )
            || windowStart <= through;
    }
}
