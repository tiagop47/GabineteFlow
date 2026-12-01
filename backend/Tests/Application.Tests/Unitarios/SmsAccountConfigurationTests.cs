using System.Net;
using GabineteFlow.Communications;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class SmsAccountConfigurationTests
{
    private static IConfiguration Baseline() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Communications:Delivery:Mode"] = "Off",
                    ["USendit:Username"] = "master-do-not-use",
                    ["USendit:Password"] = "master-secret",
                    ["USendit:CreditsPerSegmentPortugal"] = "1",
                    ["USendit:CreditsPerSegmentInternational"] = "4",
                    ["Communications:Limits:SmsCreditsPerOrganizationPerDay"] = "20",
                    ["Communications:Limits:SmsCreditsPlatformPerDay"] = "100",
                    ["Communications:RecipientHashKey"] = new string('a', 32),
                    ["Communications:AllowedRecipients:0"] = "+351910000000",
                }
            )
            .Build();

    private static Dictionary<string, string?> Account(string username) =>
        new()
        {
            ["USendit:Username"] = username,
            ["USendit:Password"] = "password-" + username,
            ["USendit:Sender"] = "EMPRESA",
            ["Communications:Delivery:Mode"] = "Sandbox",
        };

    [Fact]
    public async Task Concurrent_accounts_are_isolated_and_missing_account_never_falls_back_to_master()
    {
        var runtime = new SmsAccountConfiguration(Baseline(), true);
        var gate = new DeliveryConfiguration(runtime);
        Assert.False(gate.ChannelReady("sms"));
        await Task.WhenAll(
            Enumerable
                .Range(1, 30)
                .Select(async n =>
                {
                    using var account = runtime.Begin(Account("company-" + n));
                    await Task.Yield();
                    Assert.Equal("company-" + n, runtime["USendit:Username"]);
                    Assert.True(gate.ChannelReady("sms"), string.Join(";", gate.Sms.Missing));
                    Assert.False(gate.ChannelReady("email"));
                    using (runtime.Begin(null))
                    {
                        Assert.True(string.IsNullOrWhiteSpace(runtime["USendit:Username"]));
                        Assert.False(gate.ChannelReady("sms"));
                    }
                    Assert.Equal("company-" + n, runtime["USendit:Username"]);
                })
        );
        Assert.True(string.IsNullOrWhiteSpace(runtime["USendit:Username"]));
        Assert.False(gate.SendingEnabled);
    }

    [Fact]
    public async Task Gateway_uses_the_same_account_snapshot_and_no_account_makes_no_http_request()
    {
        var runtime = new SmsAccountConfiguration(Baseline(), true);
        var transport = new Capture();
        var gateway = new UsenditSmsGateway(
            new Clients(transport),
            runtime,
            NullLogger<UsenditSmsGateway>.Instance
        );
        var message = new SmsSubmission(Guid.NewGuid(), "351910000000", "Teste", "EMPRESA");
        Assert.Equal(DeliveryOutcome.NotAttempted, (await gateway.SendAsync(message, default)).Outcome);
        foreach (var company in new[] { "first", "second" })
        {
            using var account = runtime.Begin(Account(company));
            await gateway.SendAsync(message, default);
            Assert.Contains("username=" + company, transport.Bodies.Last());
            Assert.Contains("password=password-" + company, transport.Bodies.Last());
            Assert.Contains("sender=EMPRESA", transport.Bodies.Last());
            Assert.DoesNotContain("master", transport.Bodies.Last());
        }
        Assert.Equal(2, transport.Bodies.Count);
    }

    [Theory]
    [InlineData("https://api.usendit.pt/v2/remoteusendit.asmx/AuthenticateUser", true)]
    [InlineData("https://apitest.usendit.pt/v2/remoteusendit.asmx/AuthenticateUser", true)]
    [InlineData("https://api.usendit.pt/v2/remoteusendit.asmx/SendMessage", false)]
    [InlineData("https://example.invalid/v2/remoteusendit.asmx/AuthenticateUser", false)]
    [InlineData("http://api.usendit.pt/v2/remoteusendit.asmx/AuthenticateUser", false)]
    [InlineData("https://api.usendit.pt/v2/remoteusendit.asmx/AuthenticateUser?password=secret", false)]
    public async Task Credential_test_exception_cannot_send_messages_or_reach_other_hosts(
        string url,
        bool allowed
    )
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(Baseline());
        services.AddExternalHttpSafety();
        var transport = new Capture();
        services.AddHttpClient("USenditCredentials").ConfigurePrimaryHttpMessageHandler(() => transport);
        using var provider = services.BuildServiceProvider();
        using var client = provider
            .GetRequiredService<IHttpClientFactory>()
            .CreateClient("USenditCredentials");
        if (allowed)
            await client.PostAsync(url, new FormUrlEncodedContent(new Dictionary<string, string>()));
        else
            await Assert.ThrowsAsync<ExternalHttpSafety.BlockedRequestException>(() =>
                client.PostAsync(url, new FormUrlEncodedContent(new Dictionary<string, string>()))
            );
        Assert.Equal(allowed ? 1 : 0, transport.Bodies.Count);
    }

    private sealed class Capture : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken ct
        )
        {
            Bodies.Add(await request.Content!.ReadAsStringAsync(ct));
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent("ScheduleStatus=0&ScheduleMessageStatus=0&CreditsSpent=1"),
            };
        }
    }

    private sealed class Clients(Capture transport) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(transport, disposeHandler: false);
    }
}
