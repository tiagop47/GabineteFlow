using System.Net.Mail;
using GabineteFlow.Admin.Domain.Exceptions;

namespace GabineteFlow.Admin.Domain.Rules;

/// <summary>The platform's support contact shown to whoever manages the company. Plain text only:
/// the app renders it in links and copy, so markup and control characters are refused, not escaped.</summary>
public static class SupportContactRules
{
    public const int DisplayNameMax = 80;
    public const int EmailMax = 254;
    public const int ScheduleMax = 120;

    public static string DisplayName(string? value)
    {
        return PlainText(CommercialRules.Text(value, DisplayNameMax, "Nome do suporte"), "Nome do suporte");
    }

    public static string? Schedule(string? value)
    {
        return CommercialRules.Optional(value, ScheduleMax, "Horário do suporte") is { } text
            ? PlainText(text, "Horário do suporte")
            : null;
    }

    /// <summary>E.164. Without an international prefix ("+" or "00") only a Portuguese number
    /// (9 digits starting with 2 or 9) is accepted, so a typo never becomes another country.</summary>
    public static string? Phone(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var digits = string.Concat(value.Trim().Where(c => c is not (' ' or '-' or '(' or ')' or '.')));
        if (digits.StartsWith("00", StringComparison.Ordinal))
        {
            digits = digits[2..];
        }
        else if (digits.StartsWith('+'))
        {
            digits = digits[1..];
        }
        else if (digits.Length == 9 && digits[0] is '2' or '9')
        {
            digits = "351" + digits;
        }
        else
        {
            throw Invalid(field);
        }

        var valid =
            digits.Length is >= 8 and <= 15
            && digits.All(char.IsAsciiDigit)
            && digits[0] != '0'
            && (!digits.StartsWith("351", StringComparison.Ordinal) || digits.Length == 12);
        return valid ? "+" + digits : throw Invalid(field);
    }

    public static string? Email(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Trim();
        if (text.Length > EmailMax)
        {
            throw new AdminDomainException($"Email do suporte: máximo de {EmailMax} caracteres.");
        }

        // MailAddress also accepts "Name <a@b>" and comments: require the bare address back.
        return
            MailAddress.TryCreate(text, out var address)
            && address.Address == text
            && address.DisplayName.Length == 0
            && text.IndexOfAny(['<', '>', ' ', '"', '(', ')']) < 0
            && address.Host.Contains('.')
            ? text
            : throw new AdminDomainException("Email do suporte: indique um endereço válido.");
    }

    private static string PlainText(string text, string field)
    {
        return text.Any(c => c is '<' or '>' || char.IsControl(c))
            ? throw new AdminDomainException($"{field}: use apenas texto, sem HTML.")
            : text;
    }

    private static AdminDomainException Invalid(string field)
    {
        return new AdminDomainException(
            $"{field}: indique um número válido, por exemplo 912 345 678 ou +351 912 345 678."
        );
    }
}
