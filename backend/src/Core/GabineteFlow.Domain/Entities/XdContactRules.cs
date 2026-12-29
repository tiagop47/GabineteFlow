using System.Net.Mail;

namespace GabineteFlow.Domain.Entities;

public enum XdContactField
{
    Phone,
    Email,
}

/// <summary>
///     Which XD field holds the patient's own mobile and email. Decided by the user on 01/11/2026: ContactPhone
///     and customerscontacts stay out because they may belong to someone else, and landlines cannot receive SMS.
/// </summary>
public static class XdContactRules
{
    public const int MaxXdPhoneLength = 20;
    public const int MaxXdEmailLength = 255;

    public static string? FirstMobile(string? mobile1, string? mobile2, string? phone1, string? phone2)
    {
        foreach (var value in new[] { mobile1, mobile2 })
        {
            if (IsMobile(value))
            {
                return value!.Trim();
            }
        }

        // A general phone field holds mostly landlines: only a recognisable Portuguese mobile counts.
        foreach (var value in new[] { phone1, phone2 })
        {
            if (IsPortugueseMobile(value))
            {
                return value!.Trim();
            }
        }

        return null;
    }

    public static string? FirstEmail(string? contactEmail, string? email1)
    {
        foreach (var value in new[] { contactEmail, email1 })
        {
            if (IsEmail(value))
            {
                return value!.Trim();
            }
        }

        return null;
    }

    public static bool IsMobile(string? value)
    {
        return IsPortugueseMobile(value) || IsForeignNumber(value);
    }

    public static bool IsPortugueseMobile(string? value)
    {
        return Canonical(value) is { Length: 9 } digits
            && digits[0] == '9'
            && digits[1] is '1' or '2' or '3' or '6';
    }

    public static bool IsEmail(string? value)
    {
        var text = value?.Trim();
        return !string.IsNullOrEmpty(text)
            && text.Length <= 254
            && MailAddress.TryCreate(text, out var parsed)
            && parsed.Address == text
            && parsed.Host.Contains('.');
    }

    public static string? Clean(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    /// <summary>The same number or address in another format is not a change.</summary>
    public static bool Same(XdContactField field, string? left, string? right)
    {
        var (a, b) = (Clean(left), Clean(right));
        if (a is null || b is null)
        {
            return a is null && b is null;
        }

        return field == XdContactField.Email
            ? string.Equals(a, b, StringComparison.OrdinalIgnoreCase)
            : (Canonical(a) ?? a) == (Canonical(b) ?? b);
    }

    /// <summary>Only a value the XD field can hold, and that reads back as the same contact, may be written.</summary>
    public static bool Writable(XdContactField field, string? value)
    {
        return field == XdContactField.Email
            ? IsEmail(value) && value!.Trim().Length <= MaxXdEmailLength
            : IsMobile(value) && value!.Trim().Length <= MaxXdPhoneLength;
    }

    // Preserve values owned by XD, such as a landline or a list of addresses.
    public static bool Overwritable(XdContactField field, string? target)
    {
        return Clean(target) is null || (field == XdContactField.Email ? IsEmail(target) : IsMobile(target));
    }

    private static bool IsForeignNumber(string? value)
    {
        var text = value?.Trim();
        if (
            string.IsNullOrEmpty(text)
            || !(text.StartsWith('+') || text.StartsWith("00", StringComparison.Ordinal))
        )
        {
            return false;
        }

        return Canonical(text) is { Length: >= 9 and <= 16 } canonical && canonical[0] == '+';
    }

    // Portuguese numbers become their nine digits, any other international number "+digits"; null if not a number.
    private static string? Canonical(string? value)
    {
        var text = value?.Trim();
        if (
            string.IsNullOrEmpty(text)
            || text.Any(c => !char.IsAsciiDigit(c) && c is not (' ' or '-' or '.' or '(' or ')' or '+'))
        )
        {
            return null;
        }

        var digits = string.Concat(text.Where(char.IsAsciiDigit));
        var international = text.StartsWith('+') || text.StartsWith("00", StringComparison.Ordinal);
        if (text.StartsWith("00", StringComparison.Ordinal))
        {
            digits = digits[2..];
        }

        if (digits.Length == 12 && digits.StartsWith("351", StringComparison.Ordinal))
        {
            return digits[3..];
        }

        if (!international)
        {
            return digits.Length == 0 ? null : digits;
        }

        return digits.Length is >= 8 and <= 15 && digits[0] != '0' ? "+" + digits : null;
    }
}
