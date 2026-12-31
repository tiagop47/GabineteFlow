using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Application.Signing;

/// <summary>Status the tablet session needs beyond the global exception mapping (401 session, 410 expired).</summary>
public sealed class SigningSessionException(int status, string code) : Exception(code)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
}

/// <summary>
///     Deterministic renderer v1. The SHA-256 covers the UTF-8 bytes of the rendered text, which has no
///     timestamps, so the same template, names and choices always produce the same hash.
/// </summary>
public static class SigningDocumentRenderer
{
    public const int Version = 1;
    public const string RgpdMarketingKey = "rgpd-marketing";
    public const string PromotionalSms = "promotionalSms";
    public const string PromotionalEmail = "promotionalEmail";

    public static readonly IReadOnlyList<string> RgpdMarketingOptionKeys = [PromotionalSms, PromotionalEmail];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Render(
        string clinicName,
        string patientName,
        string title,
        int revision,
        string body,
        IReadOnlyList<DocumentTemplateOption> options,
        SigningChoices choices
    )
    {
        var text = new StringBuilder();
        text.Append(Normalize(title)).Append('\n');
        text.Append(Normalize(clinicName)).Append(" · Versão ").Append(revision).Append('\n');
        text.Append("Cliente: ").Append(Normalize(patientName)).Append("\n\n");
        text.Append(Normalize(body)).Append("\n\n");
        text.Append("Opções facultativas:\n");
        foreach (var option in options)
        {
            text.Append(Chosen(choices, option.Key) ? "[x] " : "[ ] ")
                .Append(Normalize(option.Label))
                .Append('\n');
        }

        return text.ToString();
    }

    public static string Sha256(string value)
    {
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    }

    public static SigningChoices RequireChoices(SigningChoices? choices)
    {
        return choices is { PromotionalSms: not null, PromotionalEmail: not null }
            ? choices
            : throw new DomainException("Indique cada opção (sim ou não).");
    }

    public static string OptionsJson(SigningChoices choices)
    {
        return JsonSerializer.Serialize(choices, Json);
    }

    public static SigningChoices ParseChoices(string json)
    {
        return JsonSerializer.Deserialize<SigningChoices>(json, Json) ?? new SigningChoices(false, false);
    }

    public static string TemplateOptionsJson(IReadOnlyList<DocumentTemplateOption> options)
    {
        return JsonSerializer.Serialize(options, Json);
    }

    public static IReadOnlyList<DocumentTemplateOption> ParseTemplateOptions(string json)
    {
        return JsonSerializer.Deserialize<DocumentTemplateOption[]>(json, Json) ?? [];
    }

    /// <summary>Exactly the two promotional channels, each once, with a short plain label.</summary>
    public static IReadOnlyList<DocumentTemplateOption> ValidateRgpdMarketingOptions(
        IReadOnlyList<DocumentTemplateOption>? options
    )
    {
        if (
            options is not { Count: 2 }
            || options.Any(x => x is null)
            || !options.Select(x => x.Key).Order().SequenceEqual(RgpdMarketingOptionKeys.Order())
        )
        {
            throw new DomainException(
                "As opções devem ser SMS promocional e email promocional, uma vez cada."
            );
        }

        return options
            .Select(x => new DocumentTemplateOption(
                x.Key,
                Rules.PlainText(x.Label, 300, "Opção")
                    ?? throw new DomainException("Indique o texto de cada opção.")
            ))
            .ToArray();
    }

    /// <summary>Hash of the whole submission, used to tell an identical replay from a different one.</summary>
    public static string SubmissionSha256(
        string documentSha256,
        SigningChoices choices,
        string signerName,
        IReadOnlyList<int[][]> strokes
    )
    {
        return Sha256(
            JsonSerializer.Serialize(
                new
                {
                    documentSha256,
                    choices.PromotionalSms,
                    choices.PromotionalEmail,
                    signerName,
                    strokes,
                },
                Json
            )
        );
    }

    public static string SignerName(string? value)
    {
        var name = Rules.PlainText(value, 100, "Nome do signatário");
        if (name is null || name.Length < 2)
        {
            throw new DomainException("Indique o nome de quem assina.");
        }

        return name;
    }

    private static bool Chosen(SigningChoices choices, string key)
    {
        return key switch
        {
            PromotionalSms => choices.PromotionalSms == true,
            PromotionalEmail => choices.PromotionalEmail == true,
            _ => false,
        };
    }

    private static string Normalize(string value)
    {
        return value.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
    }
}

/// <summary>Polylines of integer points normalized to 0..4096. Pressure, speed and tilt are never collected.</summary>
public static class SignatureStrokes
{
    public const int MaxCoordinate = 4096;
    public const int MaxStrokes = 6;
    public const int MaxPointsPerStroke = 250;
    public const int MaxPoints = 1200;

    public static (int Strokes, int Points) Validate(IReadOnlyList<int[][]>? strokes)
    {
        if (strokes is null || strokes.Count == 0)
        {
            throw new DomainException("Desenhe a assinatura.");
        }

        if (strokes.Count > MaxStrokes)
        {
            throw new DomainException("A assinatura tem traços a mais. Limpe e assine de novo.");
        }

        var total = 0;
        foreach (var stroke in strokes)
        {
            if (stroke is null || stroke.Length == 0 || stroke.Length > MaxPointsPerStroke)
            {
                throw new DomainException("Traço da assinatura inválido.");
            }

            foreach (var point in stroke)
            {
                if (
                    point is not { Length: 2 }
                    || point[0] is < 0 or > MaxCoordinate
                    || point[1] is < 0 or > MaxCoordinate
                )
                {
                    throw new DomainException("Ponto da assinatura inválido.");
                }
            }

            total += stroke.Length;
        }

        if (total > MaxPoints)
        {
            throw new DomainException("A assinatura tem pontos a mais. Limpe e assine de novo.");
        }

        if (total < 2)
        {
            throw new DomainException("Desenhe a assinatura.");
        }

        return (strokes.Count, total);
    }

    public static string ToJson(IReadOnlyList<int[][]> strokes)
    {
        return JsonSerializer.Serialize(strokes);
    }

    public static int[][][] FromJson(string json)
    {
        return JsonSerializer.Deserialize<int[][][]>(json) ?? [];
    }
}
