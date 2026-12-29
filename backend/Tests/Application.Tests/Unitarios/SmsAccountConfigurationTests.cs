using System.Net;
using GabineteFlow.Communications;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Primitives;
using Moq;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class SmsAccountConfigurationTests
{
    private static IConfiguration Baseline()
    {
        return new ConfigurationBuilder()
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
                    ["Communications:RecipientHashKey"] = new('a', 32),
                    ["Communications:AllowedRecipients:0"] = "+351910000000",
                }
            )
            .Build();
    }

    private static Dictionary<string, string?> Account(string username)
    {
        return new Dictionary<string, string?>
        {
            ["USendit:Username"] = username,
            ["USendit:Password"] = "password-" + username,
            ["USendit:Sender"] = "EMPRESA",
            ["Communications:Delivery:Mode"] = "Sandbox",
        };
    }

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

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Stored_resend_account_without_webhook_secret_never_inherits_platform_secret_and_fails_closed(
        string? accountSecret
    )
    {
        var platformSecret = "whsec_" + Convert.ToBase64String(Enumerable.Repeat((byte)7, 32).ToArray());
        var accountValidSecret = "whsec_" + Convert.ToBase64String(Enumerable.Repeat((byte)9, 32).ToArray());
        var baseline = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Communications:Delivery:Mode"] = "Sandbox",
                    ["Resend:ApiKey"] = "re_platform_key",
                    ["Resend:FromEmail"] = "platform@example.test",
                    ["Resend:WebhookSigningSecret"] = platformSecret,
                    ["Communications:Limits:EmailsPerOrganizationPerDay"] = "50",
                    ["Communications:Limits:EmailsPlatformPerDay"] = "200",
                    ["Communications:RecipientHashKey"] = new('a', 32),
                    ["Communications:AllowedRecipients:0"] = "test@example.test",
                }
            )
            .Build();
        var runtime = new SmsAccountConfiguration(baseline, true);
        var gate = new DeliveryConfiguration(runtime);

        // Without a stored account, the platform Resend configuration applies.
        using (runtime.Begin(EmailAccountSettings.For(null, "Sandbox")))
        {
            Assert.True(gate.ChannelReady("email"), string.Join(";", gate.Email.Missing));
            Assert.Equal(platformSecret, runtime["Resend:WebhookSigningSecret"]);
        }

        // A stored account missing a webhook secret must fail closed instead of inheriting the platform secret.
        var incomplete = new EmailAccount("re_org_key", "org@example.test", null, null, null, accountSecret);
        using (runtime.Begin(EmailAccountSettings.For(incomplete, "Sandbox")))
        {
            Assert.True(string.IsNullOrWhiteSpace(runtime["Resend:WebhookSigningSecret"]));
            Assert.False(gate.ChannelReady("email"));
        }

        // A stored account with its own valid webhook secret is ready and uses its own secret.
        var complete = incomplete with
        {
            WebhookSigningSecret = accountValidSecret,
        };
        using (runtime.Begin(EmailAccountSettings.For(complete, "Sandbox")))
        {
            Assert.Equal(accountValidSecret, runtime["Resend:WebhookSigningSecret"]);
            Assert.True(gate.ChannelReady("email"), string.Join(";", gate.Email.Missing));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Disposing_nested_account_scopes_releases_baseline_reload_subscriptions(bool storedAccounts)
    {
        var token = new ReloadSubscriptions();
        var baseline = new Mock<IConfiguration>();
        baseline.Setup(x => x.GetReloadToken()).Returns(token);
        var runtime = new SmsAccountConfiguration(baseline.Object, storedAccounts);
        _ = runtime["USendit:Username"];
        var initial = token.Active;

        using (runtime.Begin(Account("outer")))
        {
            using (runtime.Begin(Account("inner")))
            {
                Assert.Equal("inner", runtime["USendit:Username"]);
            }

            Assert.Equal("outer", runtime["USendit:Username"]);
        }

        Assert.Equal(initial, token.Active);
        Assert.True(string.IsNullOrEmpty(runtime["USendit:Username"]));
        Assert.Equal(initial, token.Active);
    }

    private sealed class ReloadSubscriptions : IChangeToken
    {
        public int Active { get; private set; }
        public bool HasChanged => false;
        public bool ActiveChangeCallbacks => true;

        public IDisposable RegisterChangeCallback(Action<object?> callback, object? state)
        {
            Active++;
            return new Subscription(() => Active--);
        }

        private sealed class Subscription(Action release) : IDisposable
        {
            public void Dispose()
            {
                release();
            }
        }
    }

    [Fact]
    public void Begin_applies_settings_overlay_over_baseline_when_stored_accounts_is_false()
    {
        var platformSecret = "whsec_" + Convert.ToBase64String(Enumerable.Repeat((byte)7, 32).ToArray());
        var accountSecret = "whsec_" + Convert.ToBase64String(Enumerable.Repeat((byte)9, 32).ToArray());
        var baseline = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Communications:Delivery:Mode"] = "Sandbox",
                    ["Resend:ApiKey"] = "re_platform_key",
                    ["Resend:FromEmail"] = "platform@example.test",
                    ["Resend:WebhookSigningSecret"] = platformSecret,
                    ["Communications:Limits:EmailsPerOrganizationPerDay"] = "50",
                    ["Communications:Limits:EmailsPlatformPerDay"] = "200",
                    ["Communications:RecipientHashKey"] = new('a', 32),
                    ["Communications:AllowedRecipients:0"] = "test@example.test",
                }
            )
            .Build();
        var runtime = new SmsAccountConfiguration(baseline, false);
        var gate = new DeliveryConfiguration(runtime);

        var incomplete = new EmailAccount("re_org_key", "org@example.test", null, null, null, null);
        using (runtime.Begin(EmailAccountSettings.For(incomplete, "Sandbox")))
        {
            Assert.Equal("re_org_key", runtime["Resend:ApiKey"]);
            Assert.True(string.IsNullOrWhiteSpace(runtime["Resend:WebhookSigningSecret"]));
            Assert.False(gate.ChannelReady("email"));
        }

        var complete = incomplete with { WebhookSigningSecret = accountSecret };
        using (runtime.Begin(EmailAccountSettings.For(complete, "Sandbox")))
        {
            Assert.Equal(accountSecret, runtime["Resend:WebhookSigningSecret"]);
            Assert.True(gate.ChannelReady("email"), string.Join(";", gate.Email.Missing));
        }

        // Empty or null overlay leaves baseline untouched when storedAccounts is false.
        using (runtime.Begin(null))
        {
            Assert.Equal(platformSecret, runtime["Resend:WebhookSigningSecret"]);
            Assert.True(gate.ChannelReady("email"), string.Join(";", gate.Email.Missing));
        }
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
        {
            await client.PostAsync(url, new FormUrlEncodedContent(new Dictionary<string, string>()));
        }
        else
        {
            await Assert.ThrowsAsync<ExternalHttpSafety.BlockedRequestException>(() =>
                client.PostAsync(url, new FormUrlEncodedContent(new Dictionary<string, string>()))
            );
        }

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
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("ScheduleStatus=0&ScheduleMessageStatus=0&CreditsSpent=1"),
            };
        }
    }

    private sealed class Clients(Capture transport) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
        {
            return new HttpClient(transport, false);
        }
    }
}
