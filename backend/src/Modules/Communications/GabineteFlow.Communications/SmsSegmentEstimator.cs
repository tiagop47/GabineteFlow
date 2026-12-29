using System.Globalization;
using System.Text;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Communications;

internal enum SmsEncoding
{
    Gsm7,
    Ucs2,
}

internal sealed record SmsEstimate(SmsEncoding Encoding, int Units, int Segments);

/// <summary>Estimates transport segments, not a provider charge or confirmed delivery.</summary>
internal static class SmsSegmentEstimator
{
    private const string BasicAlphabet =
        "@£$¥èéùìòÇ\nØø\rÅåΔ_ΦΓΛΩΠΨΣΘΞÆæßÉ !\"#¤%&'()*+,-./0123456789:;<=>?¡ABCDEFGHIJKLMNOPQRSTUVWXYZÄÖÑÜ§¿abcdefghijklmnopqrstuvwxyzäöñüà";

    private const string ExtendedAlphabet = "\f^{}\\[~]|€";

    public static SmsEstimate Estimate(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var gsmUnits = 0;
        var gsm = true;
        foreach (var character in text)
        {
            // uSendit documents UCS-2, not UTF-16. A surrogate pair cannot be silently billed as UCS-2.
            if (char.IsSurrogate(character))
            {
                throw new DomainException(
                    "O SMS contém caracteres não suportados por UCS-2 (por exemplo, emoji)."
                );
            }

            if (BasicAlphabet.Contains(character))
            {
                gsmUnits++;
            }
            else if (ExtendedAlphabet.Contains(character))
            {
                gsmUnits += 2;
            }
            else
            {
                gsm = false;
            }
        }

        var units = gsm ? gsmUnits : text.Length;
        var singleLimit = gsm ? 160 : 70;
        var multipartLimit = gsm ? 153 : 67;
        var segments =
            units == 0 ? 0
            : units <= singleLimit ? 1
            : (units + multipartLimit - 1) / multipartLimit;
        if (gsm && units > singleLimit)
        {
            // Never split the escape and character of a GSM extension across two segments.
            segments = 1;
            var used = 0;
            foreach (var character in text)
            {
                var size = ExtendedAlphabet.Contains(character) ? 2 : 1;
                if (used + size > multipartLimit)
                {
                    segments++;
                    used = 0;
                }

                used += size;
            }
        }

        return new SmsEstimate(gsm ? SmsEncoding.Gsm7 : SmsEncoding.Ucs2, units, segments);
    }

    /// <summary>Data inserted into an SMS (names, clinic, service): one letter outside GSM-7 (ã, ç, õ, á…) turns the
    /// whole message into UCS-2, 70 characters per segment, doubling its cost. Letters with a GSM-7 base lose only the
    /// accent; anything else is kept, so the estimate still sees it.</summary>
    public static string ToGsm(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? "";
        }

        var result = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            // Half of a pair (emoji) cannot be normalized alone: kept, so the estimate refuses the text as before.
            if (
                char.IsSurrogate(character)
                || BasicAlphabet.Contains(character)
                || ExtendedAlphabet.Contains(character)
            )
            {
                result.Append(character);
                continue;
            }

            var basic = character.ToString().Normalize(NormalizationForm.FormD)[0];
            result.Append(
                char.IsAsciiLetter(basic) ? basic
                : character is 'ª' ? 'a'
                : character is 'º' ? 'o'
                : character is '‘' or '’' ? '\''
                : character is '“' or '”' ? '"'
                : character is '–' or '—' ? '-'
                : character
            );
        }

        return result.ToString();
    }
}
