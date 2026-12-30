using System.Net;
using System.Text;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Communications;

/// <summary>Resolves the existing UI variables once. Inserted values are never interpreted as templates.</summary>
internal static class TemplateRenderer
{
    public static IReadOnlyList<string> Placeholders { get; } =
        Array.AsReadOnly<string>([
            "nome_paciente",
            "data_consulta",
            "hora_consulta",
            "profissional",
            "servico",
            "nome_gabinete",
            "link_confirmacao",
        ]);

    public static void Validate(string template)
    {
        Parse(template, null, false);
    }

    public static string Render(
        string template,
        IReadOnlyDictionary<string, string?> values,
        bool htmlEncodeValues = false
    )
    {
        ArgumentNullException.ThrowIfNull(values);
        return Parse(template, values, htmlEncodeValues);
    }

    private static string Parse(
        string template,
        IReadOnlyDictionary<string, string?>? values,
        bool htmlEncodeValues
    )
    {
        if (string.IsNullOrWhiteSpace(template) || template.Length > 5000)
        {
            throw new DomainException("O modelo deve conter entre 1 e 5000 caracteres.");
        }

        var result = new StringBuilder();
        var offset = 0;
        while (offset < template.Length)
        {
            var opening = template.IndexOf("{{", offset, StringComparison.Ordinal);
            var closing = template.IndexOf("}}", offset, StringComparison.Ordinal);
            if (closing >= 0 && (opening < 0 || closing < opening))
            {
                throw new DomainException("Variável de modelo mal formada.");
            }

            if (opening < 0)
            {
                result.Append(template.AsSpan(offset));
                break;
            }

            if (closing < 0)
            {
                throw new DomainException("Variável de modelo sem delimitador de fecho.");
            }

            result.Append(template.AsSpan(offset, opening - offset));
            var key = template[(opening + 2)..closing];
            if (!Placeholders.Contains(key, StringComparer.Ordinal))
            {
                throw new DomainException("O modelo contém uma variável não suportada.");
            }

            if (values is not null)
            {
                if (
                    !values.TryGetValue(key, out var value)
                    || (key != "link_confirmacao" && string.IsNullOrWhiteSpace(value))
                )
                {
                    throw new DomainException($"Falta um valor para a variável {key}.");
                }

                result.Append(htmlEncodeValues ? WebUtility.HtmlEncode(value) : value);
            }
            else
            {
                result.Append(template.AsSpan(opening, closing + 2 - opening));
            }

            if (result.Length > 20000)
            {
                throw new DomainException("A mensagem resultante excede o limite de 20000 caracteres.");
            }

            offset = closing + 2;
        }

        if (result.Length > 20000)
        {
            throw new DomainException("A mensagem resultante excede o limite de 20000 caracteres.");
        }

        return result.ToString();
    }
}
