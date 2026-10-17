using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain;

public static class Rules
{
    public static Guid Identifier(Guid value, string field) =>
        value != Guid.Empty ? value : throw new DomainException($"{field}: identificador inválido.");

    public static string? Optional(string? value, int max, string field) =>
        string.IsNullOrWhiteSpace(value) ? null : Text(value, max, field);

    public static string? Email(string? value)
    {
        var email = Optional(value, 254, "Email");
        if (
            email is not null
            && (
                !System.Net.Mail.MailAddress.TryCreate(email, out var parsed)
                || parsed.Address != email
                || !parsed.Host.Contains('.')
            )
        )
            throw new DomainException("Email inválido.");
        return email;
    }

    public static string TimeZone(string value) =>
        value is "Europe/Lisbon" or "Atlantic/Madeira" or "Atlantic/Azores" or "UTC"
            ? value
            : throw new DomainException("Selecione um fuso horário disponível.");

    public static string Text(string? value, int max, string field)
    {
        var text = value?.Trim() ?? "";
        if (text.Length == 0 || text.Length > max)
            throw new DomainException($"{field}: indique entre 1 e {max} caracteres.");
        return text;
    }

    public static void Duration(int minutes)
    {
        if (minutes is < 5 or > 480)
            throw new DomainException("A duração deve estar entre 5 e 480 minutos.");
    }

    public static void Price(decimal price)
    {
        if (price < 0 || price > 999999.99m || decimal.Round(price, 2) != price)
            throw new DomainException("Indique um preço entre 0 e 999999,99, com até duas casas decimais.");
    }
}
