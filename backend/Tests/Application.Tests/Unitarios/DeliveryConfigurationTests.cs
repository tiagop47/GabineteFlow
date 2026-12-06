using System.Net;
using GabineteFlow.Communications;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace GabineteFlow.Application.Tests.Unitarios;

// SMS and email are switched on by configuration alone (Communications:Delivery:Mode + credentials), and only when
// every safeguard of the channel is configured. Nothing here reaches a real provider: transports are local probes.
public sealed class DeliveryConfigurationTests
{
    private const string Secret = "segredo-que-nunca-aparece";

    private static readonly Dictionary<string, string?> SmsReady = new()
    {
        ["USendit:Username"] = "plataforma",
        ["USendit:Password"] = Secret,
        ["USendit:CreditsPerSegmentPortugal"] = "1",
        ["USendit:CreditsPerSegmentInternational"] = "4",
        ["Communications:Limits:SmsCreditsPerOrganizationPerDay"] = "50",
        ["Communications:Limits:SmsCreditsPlatformPerDay"] = "200",
        ["Communications:RecipientHashKey"] = "chave-estavel-de-teste-com-32-caracteres-ou-mais",
        ["Communications:AllowedRecipients:0"] = "+351 912 345 678",
        ["Communications:AllowedRecipients:1"] = "test@example.invalid",
    };

    private static readonly Dictionary<string, string?> EmailReady = new()
    {
        ["Resend:ApiKey"] = Secret,
        ["Resend:FromEmail"] = "no-reply@exemplo.pt",
        ["Resend:WebhookSigningSecret"] = "whsec_c2VjcmV0bw==",
        ["Resend:BaseUrl"] = "https://api.resend.com",
        ["Communications:Limits:EmailsPerOrganizationPerDay"] = "100",
        ["Communications:Limits:EmailsPlatformPerDay"] = "500",
    };

    private static IConfiguration Config(string? mode, params Dictionary<string, string?>[] parts)
    {
        var values = parts
            .SelectMany(x => x)
            .GroupBy(x => x.Key)
            .ToDictionary(x => x.Key, x => x.Last().Value);
        values["Communications:Delivery:Mode"] = mode;
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    [Fact]
    public void Preflight_is_channel_specific_and_never_prints_credentials()
    {
        var output = new StringWriter();
        var configuration = Config("Sandbox", SmsReady);
        Assert.Equal(0, CommunicationsModule.CheckDeliveryConfiguration(configuration, output, "sms"));
        Assert.Equal(2, CommunicationsModule.CheckDeliveryConfiguration(configuration, output, "email"));
        Assert.DoesNotContain(Secret, output.ToString());
        Assert.Contains("Resend__WebhookSigningSecret", output.ToString());
    }

    [Theory]
    [InlineData("sms", true)]
    [InlineData(null, true)]
    [InlineData("email", false)]
    public void Preflight_explains_the_scope_when_checking_sms(string? channel, bool includesSms)
    {
        using var output = new StringWriter();
        CommunicationsModule.CheckDeliveryConfiguration(Config("Off"), output, channel);
        Assert.Equal(includesSms, output.ToString().Contains("apenas a configuração local do processo"));
        Assert.Equal(includesSms, output.ToString().Contains("Admin → Integrações"));
    }

    [Theory]
    [InlineData("Resend:WebhookSigningSecret", "")]
    [InlineData("Resend:ApiKey", "")]
    [InlineData("Resend:FromEmail", "not-an-email")]
    public void Email_requires_a_valid_sender_and_delivery_signing_key(string key, string value)
    {
        var values = new Dictionary<string, string?>(EmailReady) { [key] = value };
        Assert.False(new DeliveryConfiguration(Config("Sandbox", SmsReady, values)).ChannelReady("email"));
    }

    [Fact]
    public void Live_restricted_without_any_recipient_cannot_claim_readiness()
    {
        var values = new Dictionary<string, string?>(SmsReady)
        {
            ["USendit:Endpoint"] = DeliveryConfiguration.UsenditProductionEndpoint,
            ["Communications:AllowedRecipients:0"] = "",
        };
        Assert.False(new DeliveryConfiguration(Config("Live", values)).ChannelReady("sms"));
        values["Communications:RestrictRecipients"] = "false";
        Assert.True(new DeliveryConfiguration(Config("Live", values)).ChannelReady("sms"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Ligado")]
    [InlineData("Off")]
    public void Without_an_explicit_mode_nothing_sends_even_with_every_credential(string? mode)
    {
        var delivery = new DeliveryConfiguration(Config(mode, SmsReady, EmailReady));
        Assert.Equal(DeliveryMode.Off, delivery.Mode);
        Assert.False(delivery.SendingEnabled);
        Assert.False(delivery.ChannelReady("sms"));
        Assert.False(delivery.ChannelReady("email"));
        Assert.Contains(delivery.Sms.Missing, m => m.Contains("Communications__Delivery__Mode"));
    }

    [Fact]
    public void Sandbox_sends_only_the_fully_configured_channel_and_names_what_the_other_lacks()
    {
        var delivery = new DeliveryConfiguration(Config("Sandbox", SmsReady));
        Assert.True(delivery.ChannelReady("sms"));
        Assert.Equal("apitest.usendit.pt", delivery.Sms.ProviderHost);
        Assert.False(delivery.ChannelReady("email"));
        Assert.Contains(delivery.Email.Missing, m => m.Contains("Resend__ApiKey"));
        Assert.Contains(delivery.Email.Missing, m => m.Contains("EmailsPerOrganizationPerDay"));
        // Settings are named, values never shown.
        Assert.DoesNotContain(delivery.Sms.Missing.Concat(delivery.Email.Missing), m => m.Contains(Secret));
    }

    [Theory]
    [InlineData("USendit:Password", "Credenciais uSendit")]
    [InlineData("USendit:CreditsPerSegmentPortugal", "Preço por segmento")]
    [InlineData("Communications:Limits:SmsCreditsPlatformPerDay", "Limites diários de SMS")]
    [InlineData("Communications:RecipientHashKey", "Chave estável")]
    [InlineData("Communications:AllowedRecipients:0", "Destinatários permitidos")]
    public void Each_missing_safeguard_keeps_sms_off_and_is_named(string removed, string expected)
    {
        var values = new Dictionary<string, string?>(SmsReady) { [removed] = null };
        var delivery = new DeliveryConfiguration(Config("Sandbox", values));
        Assert.False(delivery.ChannelReady("sms"));
        Assert.Contains(delivery.Sms.Missing, m => m.StartsWith(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void Sandbox_never_points_at_production_and_live_never_falls_back_to_the_test_endpoint()
    {
        var production = new Dictionary<string, string?>(SmsReady)
        {
            ["USendit:Endpoint"] = DeliveryConfiguration.UsenditProductionEndpoint,
        };
        Assert.False(new DeliveryConfiguration(Config("Sandbox", production)).ChannelReady("sms"));

        // Live without an explicit endpoint would silently hit the sandbox: refused until it is configured.
        var live = new DeliveryConfiguration(Config("Live", SmsReady));
        Assert.False(live.ChannelReady("sms"));
        Assert.Contains(live.Sms.Missing, m => m.Contains("USendit__Endpoint"));
        var ready = new DeliveryConfiguration(Config("Live", production));
        Assert.True(ready.ChannelReady("sms"));
        Assert.Equal("api.usendit.pt", ready.Sms.ProviderHost);
    }

    [Fact]
    public void Email_uses_the_configured_base_url()
    {
        var delivery = new DeliveryConfiguration(Config("Sandbox", SmsReady, EmailReady));
        Assert.True(delivery.ChannelReady("email"));
        Assert.Equal("api.resend.com", delivery.Email.ProviderHost);
        var custom = new Dictionary<string, string?>(EmailReady)
        {
            ["Resend:BaseUrl"] = "https://email.eu.example.invalid",
        };
        Assert.Equal(
            "email.eu.example.invalid",
            new DeliveryConfiguration(Config("Sandbox", SmsReady, custom)).Email.ProviderHost
        );
        var plainHttp = new Dictionary<string, string?>(EmailReady)
        {
            ["Resend:BaseUrl"] = "http://api.resend.com",
        };
        Assert.False(new DeliveryConfiguration(Config("Sandbox", SmsReady, plainHttp)).ChannelReady("email"));
    }

    [Fact]
    public void Email_preflight_blocks_a_provider_on_a_nonstandard_https_port()
    {
        var settings = new Dictionary<string, string?>(EmailReady)
        {
            ["Resend:BaseUrl"] = "https://email.eu.example.invalid:8443",
        };
        var configuration = Config("Sandbox", SmsReady, settings);
        using var output = new StringWriter();

        Assert.False(new DeliveryConfiguration(configuration).ChannelReady("email"));
        Assert.Equal(2, CommunicationsModule.CheckDeliveryConfiguration(configuration, output, "email"));
        Assert.Contains("Resend__BaseUrl", output.ToString());
    }

    [Fact]
    public async Task Http_barrier_lets_through_only_https_to_the_provider_of_a_ready_channel()
    {
        var probe = new Probe();
        using var provider = Services(Config("Sandbox", SmsReady), probe);
        var factory = provider.GetRequiredService<IHttpClientFactory>();

        using (
            var ok = await factory
                .CreateClient(UsenditSmsGateway.HttpClientName)
                .PostAsync(
                    "https://apitest.usendit.pt/v2/remoteusendit.asmx/SendMessage",
                    new StringContent("")
                )
        )
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(1, probe.Calls);

        foreach (
            var blocked in new[]
            {
                "https://api.resend.com/emails", // email is not ready
                "http://apitest.usendit.pt/v2/remoteusendit.asmx/SendMessage", // not HTTPS
                "https://exemplo.invalid/", // any other host
            }
        )
            await Assert.ThrowsAsync<ExternalHttpSafety.BlockedRequestException>(() =>
                factory.CreateClient().PostAsync(blocked, new StringContent(""))
            );
        Assert.Equal(1, probe.Calls);

        // Mode Off with the same credentials: nothing at all leaves.
        var off = new Probe();
        using var closed = Services(Config("Off", SmsReady), off);
        await Assert.ThrowsAsync<ExternalHttpSafety.BlockedRequestException>(() =>
            closed
                .GetRequiredService<IHttpClientFactory>()
                .CreateClient(UsenditSmsGateway.HttpClientName)
                .PostAsync(
                    "https://apitest.usendit.pt/v2/remoteusendit.asmx/SendMessage",
                    new StringContent("")
                )
        );
        Assert.Equal(0, off.Calls);
    }

    [Fact]
    public async Task Stored_account_base_url_proves_readiness_but_never_authorizes_its_host()
    {
        // A stored Resend.BaseUrl (Admin → Integrações) may point the SDK anywhere the Admin form
        // accepts, but ExternalHttpSafety only lets through api.resend.com and the platform
        // Resend:BaseUrl host — the stored value must not widen that list.
        var accounts = new SmsAccountConfiguration(
            Config("Sandbox", SmsReady, EmailReady),
            storedAccounts: true
        );
        var probe = new Probe();
        using var provider = Services(accounts, probe);
        var factory = provider.GetRequiredService<IHttpClientFactory>();

        using var scope = accounts.Begin(
            new Dictionary<string, string?>
            {
                ["Communications:Delivery:Mode"] = "Sandbox",
                ["Resend:BaseUrl"] = "https://evil.example.com",
            }
        );
        var delivery = new DeliveryConfiguration(accounts);
        Assert.True(delivery.ChannelReady("email"));
        Assert.Equal("evil.example.com", delivery.Email.ProviderHost);
        Assert.DoesNotContain("evil.example.com", delivery.EmailAllowedHosts);
        Assert.Contains("api.resend.com", delivery.EmailAllowedHosts);

        await Assert.ThrowsAsync<ExternalHttpSafety.BlockedRequestException>(() =>
            factory.CreateClient().PostAsync("https://evil.example.com/emails", new StringContent(""))
        );
        Assert.Equal(0, probe.Calls);
        using var ok = await factory
            .CreateClient()
            .PostAsync("https://api.resend.com/emails", new StringContent(""));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(1, probe.Calls);
    }

    [Theory]
    [InlineData("https://user:pass@api.resend.com/emails")]
    [InlineData("https://api.resend.com:8443/emails")]
    [InlineData("https://api.resend.com/emails?x=1")]
    [InlineData("https://api.resend.com/emails#frag")]
    [InlineData("https://apitest.usendit.pt:8443/v2/remoteusendit.asmx/SendMessage")]
    [InlineData("https://user:pass@apitest.usendit.pt/v2/remoteusendit.asmx/SendMessage")]
    [InlineData("https://apitest.usendit.pt/v2/remoteusendit.asmx/SendMessage?x=1")]
    [InlineData("https://apitest.usendit.pt/v2/remoteusendit.asmx/SendMessage#frag")]
    public async Task External_http_safety_blocks_userinfo_query_fragment_and_non_default_port_on_allowed_hosts(
        string blockedUrl
    )
    {
        var probe = new Probe();
        using var provider = Services(Config("Sandbox", SmsReady, EmailReady), probe);
        var factory = provider.GetRequiredService<IHttpClientFactory>();

        await Assert.ThrowsAsync<ExternalHttpSafety.BlockedRequestException>(() =>
            factory.CreateClient().PostAsync(blockedUrl, new StringContent(""))
        );
        Assert.Equal(0, probe.Calls);
    }

    [Fact]
    public async Task With_keys_in_place_the_real_gateway_sends_through_the_barrier()
    {
        var probe = new Probe(
            "<string>ScheduleStatus=SCHEDULE_OK&amp;ScheduleMessageStatus=SCHEDULED&amp;CreditsSpent=1&amp;MsgGuid=abc</string>"
        );
        var config = Config("Sandbox", SmsReady);
        using var provider = Services(config, probe);
        var gateway = new UsenditSmsGateway(
            provider.GetRequiredService<IHttpClientFactory>(),
            config,
            NullLogger<UsenditSmsGateway>.Instance
        );
        var result = await gateway.SendAsync(
            new SmsSubmission(Guid.NewGuid(), "+351912345678", "Lembrete", "Gabinete"),
            default
        );
        Assert.Equal((DeliveryOutcome.Accepted, 1), (result.Outcome, result.CreditsSpent));
        Assert.Equal("apitest.usendit.pt", probe.LastHost);
    }

    private static ServiceProvider Services(IConfiguration config, Probe probe)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(config);
        services
            .AddHttpClient(UsenditSmsGateway.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => probe);
        services.AddHttpClient(string.Empty).ConfigurePrimaryHttpMessageHandler(() => probe);
        services.AddExternalHttpSafety();
        return services.BuildServiceProvider();
    }

    // Stands in for the network: counts what got past the barrier and answers like the provider.
    private sealed class Probe(string body = "") : HttpMessageHandler
    {
        public int Calls;
        public string? LastHost;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken ct
        )
        {
            Interlocked.Increment(ref Calls);
            LastHost = request.RequestUri?.Host;
            return Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) }
            );
        }
    }
}
