using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace GabineteFlow.Communications;

internal static class RestoredSmsPlanning
{
    public const string Reason = "Planeamento SMS bloqueado: janela abrangida pelo restauro.";

    // A partial value (e.g. "07:00") would be completed with today's date and silently move the hold.
    private static readonly string[] InstantFormats =
    [
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'",
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz",
    ];

    public static bool Blocks(IConfiguration? configuration, DateTimeOffset windowStart)
    {
        var value = configuration?["GF_SMS_RESTORE_BLOCK_THROUGH"];
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        // Missing backup timestamps require a conservative interval; malformed holds fail closed.
        return !DateTimeOffset.TryParseExact(
                value,
                InstantFormats,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal,
                out var through
            )
            || windowStart <= through;
    }
}
