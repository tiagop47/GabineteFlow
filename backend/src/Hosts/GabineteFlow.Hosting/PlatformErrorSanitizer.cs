using System.Data.Common;
using System.Text.RegularExpressions;

namespace GabineteFlow.Hosting;

/// <summary>
///     Sanitiza mensagens, stack traces, URLs e identificadores antes de serem persistidos
///     no esquema admin.platform_errors ou registados nos logs estruturados.
///     Remove credenciais, connection strings, tokens JWT/Bearer, dados fiscais (NIF), emails e telefones.
///     É uma defesa adicional: não garante a remoção de conteúdo clínico ou de nomes em texto livre,
///     pelo que os chamadores devem continuar a evitar registar mensagens de exceções e payloads.
/// </summary>
public static partial class PlatformErrorSanitizer
{
    private const string Redacted = "[REDACTED]";
    private const string RedactedJwt = "[REDACTED_JWT]";
    private const string RedactedNif = "[REDACTED_NIF]";
    private const string RedactedEmail = "[REDACTED_EMAIL]";
    private const string RedactedPhone = "[REDACTED_PHONE]";
    private const string RedactedCard = "[REDACTED_CARD]";
    private const string Unsanitizable = "[REDACTED_UNSANITIZABLE]";

    // Bounds the regex work per value; longer diagnostics are cut before sanitizing (stored ones are cut further).
    private const int MaxInputLength = 64 * 1024;
    private const int TimeoutMs = 250;

    private static readonly string[] NifColumns = ["nif", "nipc", "contribuinte", "tax", "vat"];
    private static readonly string[] EmailColumns = ["email", "mail"];
    private static readonly string[] PhoneColumns = ["phone", "mobile", "telefone", "telemovel", "msisdn"];

    private static readonly string[] PersonalColumns =
    [
        "name",
        "nome",
        "birth",
        "nascimento",
        "address",
        "morada",
        "password",
        "secret",
        "token",
    ];

    /// <summary>
    ///     Sanitiza mensagens de texto livre, payloads ou stack traces.
    ///     Se a sanitização exceder o tempo limite, devolve um marcador em vez do texto original.
    /// </summary>
    public static string SanitizeText(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        var text = Bound(input);
        try
        {
            // 1. Credenciais em URLs (postgres://user:pass@host, https://user:pass@host)
            text = UrlCredentialsRegex().Replace(text, "$1" + Redacted + "@");

            // 2. Connection strings e pares chave-valor de autenticação (Password=..., secret=..., etc.)
            text = ConnectionStringPasswordRegex().Replace(text, "$1=[REDACTED]");
            text = KeyValueSecretRegex().Replace(text, "$1$2" + Redacted);

            // 3. Cabeçalhos de Autorização e tokens
            text = BearerTokenRegex().Replace(text, "Bearer " + Redacted);
            text = BasicAuthRegex().Replace(text, "Basic " + Redacted);
            text = RawJwtRegex().Replace(text, RedactedJwt);

            // 4. Propriedades JSON e elementos XML sensíveis: "password": "...", "email": "...", <msisdn>...</msisdn>
            text = JsonSensitiveFieldRegex().Replace(text, "\"$1\": \"[REDACTED]\"");
            text = XmlSensitiveElementRegex().Replace(text, RedactXmlElement);

            // 5. Detalhe de violação de restrição SQL: Key (cols)=(values), só com colunas pessoais
            text = PostgresKeyRegex().Replace(text, RedactKeyValues);

            // 6. NIF identificado em texto explicativo (ex: NIF: 123456789, contribuinte PT 123 456 789)
            text = ExplicitNifRegex().Replace(text, "$1: " + RedactedNif);

            // 7. Contactos em texto livre
            text = EmailRegex().Replace(text, RedactedEmail);

            // 8. Números de cartão de crédito (16 dígitos com ou sem separador), antes dos telefones
            text = CreditCardRegex().Replace(text, RedactedCard);

            // 9. Telefones internacionais (+/00), msisdn 351… e números portugueses de 9 dígitos (2x/9x)
            text = PhoneRegex().Replace(text, RedactedPhone);
            text = StandaloneTaxNumberRegex().Replace(text, RedactedNif);

            return text;
        }
        catch (RegexMatchTimeoutException)
        {
            // Fail closed: a half-sanitized text could still carry what was not reached.
            return Unsanitizable;
        }
    }

    /// <summary>
    ///     Sanitiza caminhos de pedido HTTP e parâmetros da Query String,
    ///     mantendo parâmetros diagnósticos inócuos e mascarando tokens, passwords, segredos e contactos.
    /// </summary>
    public static string SanitizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "/";
        }

        try
        {
            var text = QueryParamSecretRegex().Replace(Bound(path), Redacted);
            text = RawJwtRegex().Replace(text, RedactedJwt);
            text = EmailRegex().Replace(text, RedactedEmail);
            return PhoneRegex().Replace(text, RedactedPhone);
        }
        catch (RegexMatchTimeoutException)
        {
            return Unsanitizable;
        }
    }

    /// <summary>
    ///     Descrição técnica de uma falha para logs: cadeia de tipos e código SQLSTATE, nunca a mensagem,
    ///     que pode citar parâmetros, contactos ou respostas de fornecedores.
    /// </summary>
    public static (string Types, string? Code) Describe(Exception exception)
    {
        var types = new List<string>(4);
        string? code = null;
        for (
            var current = exception;
            current is not null && types.Count < 4;
            current = current.InnerException
        )
        {
            types.Add(current.GetType().Name);
            if (
                code is null
                && current is DbException { SqlState: { Length: 5 } state }
                && state.All(char.IsAsciiLetterOrDigit)
            )
            {
                code = state;
            }
        }

        return (string.Join('>', types), code);
    }

    private static string Bound(string input)
    {
        // Truncation can split a quoted secret and prevent its pattern from matching.
        return input.Length <= MaxInputLength ? input : Unsanitizable;
    }

    private static string RedactXmlElement(Match match)
    {
        var tag = match.Groups[1].Value;
        return string.Equals(tag, match.Groups[2].Value, StringComparison.OrdinalIgnoreCase)
            ? $"<{tag}>{Redacted}</{tag}>"
            : match.Value;
    }

    private static string RedactKeyValues(Match match)
    {
        var columns = match.Groups[1].Value;
        var placeholder =
            HasAny(columns, NifColumns) ? RedactedNif
            : HasAny(columns, EmailColumns) ? RedactedEmail
            : HasAny(columns, PhoneColumns) ? RedactedPhone
            : HasAny(columns, PersonalColumns) ? Redacted
            : null;
        // Technical keys (ids, dates, states) stay: they are what identifies the conflicting row.
        return placeholder is null ? match.Value : $"Key ({columns})=({placeholder})";
    }

    private static bool HasAny(string columns, string[] names)
    {
        return names.Any(name => columns.Contains(name, StringComparison.OrdinalIgnoreCase));
    }

    // --- Regexes pré-compiladas com Source Generator (.NET 10), com tempo limite ---

    [GeneratedRegex(@"(?i)\b([a-z][a-z0-9+.-]*://)[^/\s:@]+:[^/\s@]+@", RegexOptions.None, TimeoutMs)]
    private static partial Regex UrlCredentialsRegex();

    [GeneratedRegex(
        @"(?i)\b(Password|Pwd)\s*=\s*(?:""(?:[^""]|"""")*""|'(?:[^']|'')*'|[^;\r\n]*)",
        RegexOptions.None,
        TimeoutMs
    )]
    private static partial Regex ConnectionStringPasswordRegex();

    [GeneratedRegex(
        @"(?i)\b(api[-_]?key|client[-_]?secret|secret|password|passphrase|senha|pwd|auth[-_]?token|access[-_]?token|refresh[-_]?token|private[-_]?key)(\s*[:=]\s*)(?:""[^""]*""|'[^']*'|[^\s;""',&]+)",
        RegexOptions.None,
        TimeoutMs
    )]
    private static partial Regex KeyValueSecretRegex();

    [GeneratedRegex(@"Bearer\s+[A-Za-z0-9\-_\.~+/=]+", RegexOptions.None, TimeoutMs)]
    private static partial Regex BearerTokenRegex();

    [GeneratedRegex(@"Basic\s+[A-Za-z0-9+/=]+", RegexOptions.None, TimeoutMs)]
    private static partial Regex BasicAuthRegex();

    [GeneratedRegex(
        @"\beyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\b",
        RegexOptions.None,
        TimeoutMs
    )]
    private static partial Regex RawJwtRegex();

    // Keys ending in a sensitive name (patientEmail, phoneNumber, accessToken), but not flags such as emailEnabled;
    // string values honour escaped quotes, and numeric values are covered too.
    [GeneratedRegex(
        @"(?i)""(\w*(?:password|passwd|senha|secret|token|apikey|api_key|card_number|cardnumber|cvv|nif|nipc|contribuinte|taxnumber|tax_number|vatnumber|email|phone|mobile|telefone|telemovel|telemóvel|msisdn|messagetext|message_text|body|html)(?:_?(?:address|number))?|to|cc|bcc|recipient|recipients|text)""\s*:\s*(?:""(?:[^""\\]|\\.)*""|\+?\d[\d.eE+-]*)",
        RegexOptions.None,
        TimeoutMs
    )]
    private static partial Regex JsonSensitiveFieldRegex();

    [GeneratedRegex(
        @"(?i)<((?:\w+:)?(?:password|senha|secret|token|apikey|msisdn|email|phone|mobile|nif|messagetext))>[^<]*</([^>]+)>",
        RegexOptions.None,
        TimeoutMs
    )]
    private static partial Regex XmlSensitiveElementRegex();

    [GeneratedRegex(@"(?i)Key\s*\(([^)]*)\)=\(([^)]*)\)", RegexOptions.None, TimeoutMs)]
    private static partial Regex PostgresKeyRegex();

    [GeneratedRegex(
        @"(?i)\b(nif|nipc|contribuinte|vat|tax[-_ ]?number)\b[\s:=#""]*(?:PT\s?)?\d{3}\s?\d{3}\s?\d{3}\b",
        RegexOptions.None,
        TimeoutMs
    )]
    private static partial Regex ExplicitNifRegex();

    [GeneratedRegex(@"(?<![\w.%+-])[\w.%+-]+(?:@|%40)[\w-]+(?:\.[\w-]+)+", RegexOptions.None, TimeoutMs)]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"(?<![\w-])(?:\d{4}[ -]?){3}\d{4}(?![\w-])", RegexOptions.None, TimeoutMs)]
    private static partial Regex CreditCardRegex();

    // Digit runs bounded by non-word characters, so GUIDs, trace ids, ticks and IP addresses are not touched.
    [GeneratedRegex(
        @"(?<![\w.+-])(?:(?:\+|00)\d{1,3}[ .-]?(?:\(0\)[ ]?)?\d(?:[ .-]?\d){6,12}|(?:351[ ]?)?(?:9[1236]|2[1-9])\d[ ]?\d{3}[ ]?\d{3})(?![\w-]|\.\d)",
        RegexOptions.None,
        TimeoutMs
    )]
    private static partial Regex PhoneRegex();

    [GeneratedRegex(@"(?<![\w.+-])[1-9]\d{8}(?![\w.-])", RegexOptions.None, TimeoutMs)]
    private static partial Regex StandaloneTaxNumberRegex();

    [GeneratedRegex(
        @"(?i)(?<=[?&](?:token|secret|password|pwd|apikey|api_key|key|auth|code|sig|signature|nif|access_token|refresh_token|cvv|card_number|query|q|search|name|email|phone|mobile|telefone|telemovel|msisdn|to|recipient|username|user|birthdate|taxnumber)=)[^&\s]+",
        RegexOptions.None,
        TimeoutMs
    )]
    private static partial Regex QueryParamSecretRegex();
}
