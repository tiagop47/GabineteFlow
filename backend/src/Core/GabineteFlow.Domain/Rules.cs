using System.Net.Mail;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain;

public static class Rules
{
    /// <summary>
    ///     Longest possible appointment. Overlap queries use it as a lower bound on StartsAt
    ///     (nothing starting earlier can still be running), which keeps them on an index range instead of
    ///     scanning every past appointment.
    /// </summary>
    public const int MaxDurationMinutes = 480;

    public static Guid Identifier(Guid value, string field)
    {
        return value != Guid.Empty ? value : throw new DomainException($"{field}: identificador inválido.");
    }

    public static string? Optional(string? value, int max, string field)
    {
        return string.IsNullOrWhiteSpace(value) ? null : Text(value, max, field);
    }

    /// <summary>
    ///     Optional free text shown publicly or in lists: trimmed, empty becomes null, no control characters
    ///     (line breaks only when multiline), so it cannot carry NUL or hidden terminal sequences.
    /// </summary>
    public static string? PlainText(string? value, int max, string field, bool multiline = false)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (text.Length > max)
        {
            throw new DomainException($"{field}: máximo {max} caracteres.");
        }

        if (text.Any(c => char.IsControl(c) && !(multiline && c is '\n' or '\r' or '\t')))
        {
            throw new DomainException($"{field}: contém caracteres inválidos.");
        }

        return text;
    }

    public static string? Email(string? value)
    {
        var email = Optional(value, 254, "Email");
        if (
            email is not null
            && (
                !MailAddress.TryCreate(email, out var parsed)
                || parsed.Address != email
                || !parsed.Host.Contains('.')
            )
        )
        {
            throw new DomainException("Email inválido.");
        }

        return email;
    }

    public static string TimeZone(string value)
    {
        return value is "Europe/Lisbon" or "Atlantic/Madeira" or "Atlantic/Azores" or "UTC"
            ? value
            : throw new DomainException("Selecione um fuso horário disponível.");
    }

    /// <summary>
    ///     First instant of a civil calendar day in <paramref name="zone" />, safe across EU DST transitions
    ///     (including Atlantic/Azores where 00:00 is skipped on spring-forward and repeated on fall-back).
    /// </summary>
    public static DateTimeOffset LocalDayStart(DateOnly day, TimeZoneInfo zone)
    {
        var local = DateTime.SpecifyKind(day.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local))
        {
            local = local.AddMinutes(1);
        }

        var offset = zone.IsAmbiguousTime(local)
            ? zone.GetAmbiguousTimeOffsets(local).Max()
            : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset);
    }

    public static DateTimeOffset LocalDayStartUtc(DateOnly day, TimeZoneInfo zone)
    {
        return LocalDayStart(day, zone).ToUniversalTime();
    }

    public static string Text(string? value, int max, string field)
    {
        var text = value?.Trim() ?? "";
        if (text.Length == 0 || text.Length > max)
        {
            throw new DomainException($"{field}: indique entre 1 e {max} caracteres.");
        }

        return text;
    }

    public static void Duration(int minutes)
    {
        if (minutes is < 5 or > MaxDurationMinutes)
        {
            throw new DomainException($"A duração deve estar entre 5 e {MaxDurationMinutes} minutos.");
        }
    }

    public static void TaxRate(decimal rate)
    {
        if (rate < 0 || rate > 100 || decimal.Round(rate, 2) != rate)
        {
            throw new DomainException("Indique uma taxa de IVA entre 0 e 100, com até duas casas decimais.");
        }
    }

    public static void Price(decimal price)
    {
        if (price < 0 || price > 999999.99m || decimal.Round(price, 2) != price)
        {
            throw new DomainException("Indique um preço entre 0 e 999999,99, com até duas casas decimais.");
        }
    }
}
