using System.Text.RegularExpressions;

namespace GabineteFlow.Admin.Core.Safety;

/// <summary>
/// Sanitiza mensagens, stack traces, URLs e identificadores antes de serem persistidos
/// no esquema admin.platform_errors ou registados nos logs estruturados.
/// Remove credenciais, connection strings, tokens JWT/Bearer, dados fiscais (NIF) e PII.
/// </summary>
public static partial class PlatformErrorSanitizer
{
    private const string Redacted = "[REDACTED]";
    private const string RedactedJwt = "[REDACTED_JWT]";
    private const string RedactedNif = "[REDACTED_NIF]";
    private const string RedactedEmail = "[REDACTED_EMAIL]";
    private const string RedactedPhone = "[REDACTED_PHONE]";
    private const string RedactedCard = "[REDACTED_CARD]";

    /// <summary>
    /// Sanitiza mensagens de texto livre, payloads ou stack traces.
    /// </summary>
    public static string SanitizeText(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return string.Empty;

        var text = input;

        // 1. Connection strings e pares chave-valor de autenticação (Password=..., secret=..., etc.)
        text = ConnectionStringPasswordRegex().Replace(text, "$1=[REDACTED]");
        text = KeyValueSecretRegex().Replace(text, "$1$2" + Redacted);

        // 2. Cabeçalhos de Autorização e tokens
        text = BearerTokenRegex().Replace(text, "Bearer " + Redacted);
        text = BasicAuthRegex().Replace(text, "Basic " + Redacted);
        text = RawJwtRegex().Replace(text, RedactedJwt);

        // 3. Propriedades JSON sensíveis: "password": "...", "nif": "..."
        text = JsonSensitiveFieldRegex().Replace(text, "\"$1\": \"[REDACTED]\"");

        // 4. Mensagens de erro de violação de restrição SQL (ex.: Postgres unique constraint violation)
        text = PostgresNifConstraintRegex().Replace(text, "Key ($1)=(" + RedactedNif + ")");
        text = PostgresEmailConstraintRegex().Replace(text, "Key ($1)=(" + RedactedEmail + ")");
        text = PostgresPhoneConstraintRegex().Replace(text, "Key ($1)=(" + RedactedPhone + ")");

        // 5. NIF isolado em texto explicativo (ex: NIF: 123456789)
        text = ExplicitNifRegex().Replace(text, "$1: " + RedactedNif);

        // 6. Números de cartão de crédito (16 dígitos com ou sem separador)
        text = CreditCardRegex().Replace(text, RedactedCard);

        return text;
    }

    /// <summary>
    /// Sanitiza caminhos de pedido HTTP e parâmetros da Query String,
    /// mantendo parâmetros diagnósticos inócuos e mascarando tokens, passwords e segredos.
    /// </summary>
    public static string SanitizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "/";

        return QueryParamSecretRegex().Replace(path, Redacted);
    }

    // --- Regexes pré-compiladas com Source Generator (.NET 10) ---

    [GeneratedRegex(@"(?i)\b(Password|Pwd)\s*=\s*[^;]+", RegexOptions.Compiled)]
    private static partial Regex ConnectionStringPasswordRegex();

    [GeneratedRegex(
        @"(?i)\b(api[-_]?key|client[-_]?secret|secret|password|pwd|auth[-_]?token)(\s*[:=]\s*)['""]?([^\s;""',&]+)['""]?",
        RegexOptions.Compiled
    )]
    private static partial Regex KeyValueSecretRegex();

    [GeneratedRegex(@"Bearer\s+[A-Za-z0-9\-_\.~+/=]+", RegexOptions.Compiled)]
    private static partial Regex BearerTokenRegex();

    [GeneratedRegex(@"Basic\s+[A-Za-z0-9+/=]+", RegexOptions.Compiled)]
    private static partial Regex BasicAuthRegex();

    [GeneratedRegex(
        @"\beyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\b",
        RegexOptions.Compiled
    )]
    private static partial Regex RawJwtRegex();

    [GeneratedRegex(
        @"(?i)""(password|senha|secret|token|apiKey|api_key|accessToken|refreshToken|card_number|cvv|nif)""\s*:\s*""[^""]*""",
        RegexOptions.Compiled
    )]
    private static partial Regex JsonSensitiveFieldRegex();

    [GeneratedRegex(@"(?i)Key\s*\((nif|contribuinte)\)=\(([^)]+)\)", RegexOptions.Compiled)]
    private static partial Regex PostgresNifConstraintRegex();

    [GeneratedRegex(@"(?i)Key\s*\((email)\)=\(([^)]+)\)", RegexOptions.Compiled)]
    private static partial Regex PostgresEmailConstraintRegex();

    [GeneratedRegex(@"(?i)Key\s*\((phone|mobile|telemovel|telefone)\)=\(([^)]+)\)", RegexOptions.Compiled)]
    private static partial Regex PostgresPhoneConstraintRegex();

    [GeneratedRegex(@"(?i)\b(nif|contribuinte)[\s:=]+([1235689]\d{8})\b", RegexOptions.Compiled)]
    private static partial Regex ExplicitNifRegex();

    [GeneratedRegex(@"\b(?:\d{4}[ -]?){3}\d{4}\b", RegexOptions.Compiled)]
    private static partial Regex CreditCardRegex();

    [GeneratedRegex(
        @"(?i)(?<=[?&](?:token|secret|password|pwd|apikey|api_key|key|auth|code|sig|signature|nif|access_token|refresh_token|cvv|card_number|query|q|search|name|email|phone|telefone|taxnumber)=)[^&\s]+",
        RegexOptions.Compiled
    )]
    private static partial Regex QueryParamSecretRegex();
}
