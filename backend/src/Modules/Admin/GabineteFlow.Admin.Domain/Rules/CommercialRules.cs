using GabineteFlow.Admin.Domain.Exceptions;

namespace GabineteFlow.Admin.Domain.Rules;

public static class CommercialRules
{
    public static Guid Identifier(Guid value, string field)
    {
        return value != Guid.Empty
            ? value
            : throw new AdminDomainException($"{field}: identificador inválido.");
    }

    public static string Text(string? value, int max, string field, int min = 1)
    {
        var text = value?.Trim() ?? "";
        if (text.Length < min || text.Length > max)
        {
            throw new AdminDomainException($"{field}: indique entre {min} e {max} caracteres.");
        }

        return text;
    }

    public static string? Optional(string? value, int max, string field)
    {
        var text = value?.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (text.Length > max)
        {
            throw new AdminDomainException($"{field}: máximo de {max} caracteres.");
        }

        return text;
    }

    public static string TimeZone(string? value)
    {
        var zone = string.IsNullOrWhiteSpace(value) ? "Europe/Lisbon" : value.Trim();
        try
        {
            _ = TimeZoneInfo.FindSystemTimeZoneById(zone);
            return zone;
        }
        catch (TimeZoneNotFoundException)
        {
            throw new AdminDomainException($"Fuso horário '{zone}' não é suportado pelo sistema.");
        }
    }

    public static int Positive(int value, string field)
    {
        return value > 0 ? value : throw new AdminDomainException($"{field}: deve ser maior que zero.");
    }
}
