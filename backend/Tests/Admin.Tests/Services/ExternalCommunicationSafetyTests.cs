using GabineteFlow.Communications;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Admin.Tests.Services;

public sealed class ExternalCommunicationSafetyTests
{
    [Fact]
    public async Task Default_and_named_clients_never_reach_transport_even_for_parallel_repeated_requests()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["USendit:ApiKey"] = "configured-does-not-enable-sending",
                    ["Resend:ApiKey"] = "configured-does-not-enable-sending",
                }
            )
            .Build();
        var probe = new TransportProbe();
        services.AddHttpClient("paid-provider").ConfigurePrimaryHttpMessageHandler(() => probe);
        services.AddHttpClient(string.Empty).ConfigurePrimaryHttpMessageHandler(() => probe);
        services.AddExternalHttpSafety();
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IHttpClientFactory>();
        var tasks = Enumerable
            .Range(0, 30)
            .Select(async i =>
            {
                using var client = factory.CreateClient(i % 2 == 0 ? "paid-provider" : string.Empty);
                using var request = new HttpRequestMessage(
                    i % 3 == 0 ? HttpMethod.Get : HttpMethod.Post,
                    "https://provider.invalid/messages"
                );
                await Assert.ThrowsAsync<ExternalHttpSafety.BlockedRequestException>(() =>
                    client.SendAsync(request)
                );
            });
        await Task.WhenAll(tasks);
        Assert.Equal(0, probe.Calls);
    }

    private sealed class TransportProbe : HttpMessageHandler
    {
        public int Calls;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken ct
        )
        {
            Interlocked.Increment(ref Calls);
            throw new InvalidOperationException("A cost-bearing transport must never be reached.");
        }
    }
}
