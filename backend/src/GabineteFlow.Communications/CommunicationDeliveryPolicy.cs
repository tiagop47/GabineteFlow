using Microsoft.Extensions.Configuration;

namespace GabineteFlow.Communications;

/// <summary>Communications:Delivery:Mode. Off unless configured: nothing is planned, queued or sent.
/// Sandbox: uSendit's test endpoint and only the listed recipients. Live: the configured production endpoints.</summary>
internal enum DeliveryMode
{
    Off,
    Sandbox,
    Live,
}

/// <summary>Whether one channel can send, and what the configuration still lacks (names of settings, never values).</summary>
internal sealed record ChannelReadiness(
    string Channel,
    bool Ready,
    IReadOnlyList<string> Missing,
    string? ProviderHost
);

/// <summary>The single switch over real SMS/email delivery, read from configuration. A channel sends only when the mode
/// is Sandbox or Live and everything it needs to send safely is configured: credentials, the account's confirmed price
/// (SMS), daily limits, the stable recipient key and, in Sandbox, the list of allowed recipients. The HTTP barrier
/// (<see cref="ExternalHttpSafety"/>) lets through only the provider host of a ready channel.</summary>
internal sealed class DeliveryConfiguration(IConfiguration configuration) : IDeliveryGate
{
    public const string UsenditProductionEndpoint = "https://api.usendit.pt/v2/remoteusendit.asmx";
    private const string MailgunDefaultBaseUrl = "https://api.mailgun.net/v3";

    public DeliveryMode Mode => ReadMode(configuration);

    public bool SendingEnabled => Sms.Ready || Email.Ready;

    public bool ChannelReady(string channel) => For(channel).Ready;

    public ChannelReadiness For(string channel) => channel == "sms" ? Sms : Email;

    public ChannelReadiness Sms
    {
        get
        {
            var missing = new List<string>();
            Require(
                missing,
                Has("USendit:Username") && Has("USendit:Password"),
                "Credenciais uSendit (USendit__Username, USendit__Password)"
            );
            Require(
                missing,
                Positive("USendit:CreditsPerSegmentPortugal")
                    && Positive("USendit:CreditsPerSegmentInternational"),
                "Preço por segmento confirmado com a Sendit (USendit__CreditsPerSegmentPortugal, USendit__CreditsPerSegmentInternational)"
            );
            Require(
                missing,
                Positive("Communications:Limits:SmsCreditsPerOrganizationPerDay")
                    && Positive("Communications:Limits:SmsCreditsPlatformPerDay"),
                "Limites diários de SMS (Communications__Limits__SmsCreditsPerOrganizationPerDay, Communications__Limits__SmsCreditsPlatformPerDay)"
            );
            Common(missing, "sms");
            var endpoint = configuration["USendit:Endpoint"];
            if (Mode == DeliveryMode.Sandbox)
                Require(
                    missing,
                    string.IsNullOrWhiteSpace(endpoint) || Same(endpoint, UsenditSmsGateway.SandboxEndpoint),
                    "Em Sandbox o endpoint uSendit tem de ser o de testes (remova USendit__Endpoint ou use "
                        + UsenditSmsGateway.SandboxEndpoint
                        + ")"
                );
            if (Mode == DeliveryMode.Live)
                Require(
                    missing,
                    Https(endpoint) && !Same(endpoint!, UsenditSmsGateway.SandboxEndpoint),
                    "Endpoint de produção uSendit explícito (USendit__Endpoint="
                        + UsenditProductionEndpoint
                        + ")"
                );
            var effective = string.IsNullOrWhiteSpace(endpoint)
                ? UsenditSmsGateway.SandboxEndpoint
                : endpoint;
            return Result("sms", missing, Host(effective));
        }
    }

    public ChannelReadiness Email
    {
        get
        {
            if (configuration is SmsAccountConfiguration runtime)
                return new DeliveryConfiguration(runtime.Baseline).Email;
            var missing = new List<string>();
            Require(
                missing,
                Has("Mailgun:ApiKey") && Has("Mailgun:Domain"),
                "Credenciais Mailgun (Mailgun__ApiKey, Mailgun__Domain)"
            );
            Require(
                missing,
                Has("Mailgun:WebhookSigningKey"),
                "Assinatura dos relatórios de entrega (Mailgun__WebhookSigningKey; diferente da API key)"
            );
            var domain = configuration["Mailgun:Domain"];
            Require(
                missing,
                Uri.CheckHostName(domain ?? "") == UriHostNameType.Dns && domain!.Contains('.'),
                "Domínio de envio Mailgun válido (Mailgun__Domain)"
            );
            var sender = configuration["Mailgun:FromEmail"];
            Require(
                missing,
                string.IsNullOrWhiteSpace(sender)
                    || (
                        System.Net.Mail.MailAddress.TryCreate(sender, out var address)
                        && address.Address == sender
                        && address.Host.Equals(domain, StringComparison.OrdinalIgnoreCase)
                    ),
                "Remetente do domínio Mailgun (Mailgun__FromEmail; vazio usa no-reply@domínio)"
            );
            Require(
                missing,
                Positive("Communications:Limits:EmailsPerOrganizationPerDay")
                    && Positive("Communications:Limits:EmailsPlatformPerDay"),
                "Limites diários de email (Communications__Limits__EmailsPerOrganizationPerDay, Communications__Limits__EmailsPlatformPerDay)"
            );
            var baseUrl = configuration["Mailgun:BaseUrl"];
            Require(
                missing,
                string.IsNullOrWhiteSpace(baseUrl) || Https(baseUrl),
                "Mailgun__BaseUrl tem de ser HTTPS (ex.: https://api.eu.mailgun.net/v3 para domínios na UE)"
            );
            Common(missing, "email");
            return Result(
                "email",
                missing,
                Host(string.IsNullOrWhiteSpace(baseUrl) ? MailgunDefaultBaseUrl : baseUrl)
            );
        }
    }

    public static DeliveryMode ReadMode(IConfiguration configuration) =>
        Enum.TryParse<DeliveryMode>(
            configuration["Communications:Delivery:Mode"],
            ignoreCase: true,
            out var mode
        ) && Enum.IsDefined(mode)
            ? mode
            : DeliveryMode.Off;

    private void Common(List<string> missing, string channel)
    {
        Require(
            missing,
            (configuration["Communications:RecipientHashKey"]?.Length ?? 0) >= 32,
            "Chave estável de destinatários com 32+ caracteres (Communications__RecipientHashKey)"
        );
        var restricted = !string.Equals(
            configuration["Communications:RestrictRecipients"],
            "false",
            StringComparison.OrdinalIgnoreCase
        );
        if (Mode == DeliveryMode.Sandbox || restricted)
            Require(
                missing,
                configuration
                    .GetSection("Communications:AllowedRecipients")
                    .GetChildren()
                    .Any(x => ValidRecipient(channel, x.Value))
                    && (Mode != DeliveryMode.Sandbox || restricted),
                "Destinatários permitidos para testes (Communications__AllowedRecipients__0, …); obrigatório em Sandbox e em Live restrito"
            );
    }

    private static bool ValidRecipient(string channel, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;
        try
        {
            _ = RecipientGuard.NormalizeRecipient(channel, value);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private ChannelReadiness Result(string channel, List<string> missing, string? host)
    {
        if (Mode == DeliveryMode.Off)
            missing.Insert(0, "Modo de envio desligado (Communications__Delivery__Mode=Sandbox ou Live)");
        return new(channel, missing.Count == 0, missing, host);
    }

    private static void Require(List<string> missing, bool ok, string what)
    {
        if (!ok)
            missing.Add(what);
    }

    private bool Has(string key) => !string.IsNullOrWhiteSpace(configuration[key]);

    private bool Positive(string key) => int.TryParse(configuration[key], out var value) && value > 0;

    private static bool Https(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;

    private static bool Same(string a, string b) =>
        string.Equals(a.Trim().TrimEnd('/'), b.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    private static string? Host(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : null;
}
