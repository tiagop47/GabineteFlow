using GabineteFlow.Communications;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed class SmsBalanceReaderTests
{
    private sealed class Handler(string body) : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken ct
        )
        {
            Paths.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(
                new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(body) }
            );
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private static UsenditSmsGateway Gateway(Handler handler, bool configured = true) =>
        new(
            new Factory(handler),
            new ConfigurationBuilder()
                .AddInMemoryCollection(
                    configured
                        ? new Dictionary<string, string?>
                        {
                            ["USendit:Username"] = "conta",
                            ["USendit:Password"] = "segredo",
                        }
                        : []
                )
                .Build(),
            NullLogger<UsenditSmsGateway>.Instance
        );

    private const string Ok =
        "<AuthenticateResult><AuthenticateResultStatus>SUCCESS</AuthenticateResultStatus><UserCredits>42</UserCredits></AuthenticateResult>";

    [Fact]
    public async Task Reads_the_credits_without_sending_anything()
    {
        var handler = new Handler(Ok);

        var (credits, error) = await Gateway(handler).ReadBalanceAsync(default);

        Assert.Equal(42, credits);
        Assert.Null(error);
        Assert.EndsWith("/AuthenticateUser", Assert.Single(handler.Paths));
    }

    [Theory]
    [InlineData(
        "<r><AuthenticateResultStatus>USER_UNKNOWN</AuthenticateResultStatus></r>",
        "usendit_authentication_refused"
    )]
    [InlineData(
        "<r><AuthenticateResultStatus>SUCCESS</AuthenticateResultStatus><UserCredits>-1</UserCredits></r>",
        "usendit_invalid_balance"
    )]
    [InlineData(
        "<r><AuthenticateResultStatus>SUCCESS</AuthenticateResultStatus></r>",
        "usendit_invalid_balance"
    )]
    [InlineData("isto não é xml", "usendit_invalid_response")]
    public async Task An_unclear_answer_is_never_taken_for_a_balance(string body, string expected)
    {
        var (credits, error) = await Gateway(new Handler(body)).ReadBalanceAsync(default);

        Assert.Null(credits);
        Assert.Equal(expected, error);
    }

    [Fact]
    public async Task Without_credentials_nothing_is_called()
    {
        var handler = new Handler(Ok);

        var (credits, error) = await Gateway(handler, configured: false).ReadBalanceAsync(default);

        Assert.Null(credits);
        Assert.Equal("usendit_not_configured", error);
        Assert.Empty(handler.Paths);
    }
}

public sealed class SmsBalanceReadingTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 2, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_failed_reading_keeps_the_last_known_balance_and_its_date()
    {
        var reading = new SmsBalanceReading(Guid.NewGuid());
        reading.Record(50, Now);

        reading.RecordFailure("usendit_unavailable", Now.AddHours(1));

        Assert.Equal(50, reading.Credits);
        Assert.Equal(Now, reading.ReadAt);
        Assert.Equal(Now.AddHours(1), reading.CheckedAt);
        Assert.Equal("usendit_unavailable", reading.LastError);
    }
}
