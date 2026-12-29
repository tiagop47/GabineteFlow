using System.Net;
using System.Net.Sockets;
using System.Text;
using GabineteFlow.Communications;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;

namespace GabineteFlow.Application.Tests.Unitarios;

// A 307/308 from the provider must surface as the response itself: replaying the POST (patient
// link and API key headers included) at an unchecked Location would bypass ExternalHttpSafety.
public sealed class ResendRedirectTests
{
    [Theory]
    [InlineData(307)]
    [InlineData(308)]
    public async Task Redirect_response_is_returned_not_followed(int status)
    {
        using var handler = CommunicationsModule.CreateProviderPrimaryHandler();
        using var http = new HttpClient(handler);
        await AssertRedirectReturnedAsync(http, status);
    }

    [Theory]
    [InlineData(307)]
    [InlineData(308)]
    public async Task Usendit_transport_returns_the_redirect_response_without_replaying_the_post(int status)
    {
        var services = new ServiceCollection();
        services.AddCommunications(new ConfigurationBuilder().Build(), CommunicationsHost.Api, "Host=unused");
        // Exercise the named primary transport on loopback; the HTTPS allowlist is covered separately.
        services.RemoveAll<IHttpMessageHandlerBuilderFilter>();
        using var provider = services.BuildServiceProvider();
        using var http = provider
            .GetRequiredService<IHttpClientFactory>()
            .CreateClient(UsenditSmsGateway.HttpClientName);
        await AssertRedirectReturnedAsync(http, status);
    }

    private static async Task AssertRedirectReturnedAsync(HttpClient http, int status)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var requests = 0;
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            await ReadPostAsync(stream, CancellationToken.None);
            requests++;
            var reason = status == 307 ? "Temporary Redirect" : "Permanent Redirect";
            var response =
                $"HTTP/1.1 {status} {reason}\r\nLocation: /must-not-be-followed\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
            var bytes = Encoding.ASCII.GetBytes(response);
            await stream.WriteAsync(bytes);
            await stream.FlushAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            try
            {
                using var redirected = await listener.AcceptTcpClientAsync(timeout.Token);
                requests++;
                await ReadPostAsync(redirected.GetStream(), timeout.Token);
                await redirected
                    .GetStream()
                    .WriteAsync(
                        "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(),
                        timeout.Token
                    );
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
        });

        using var content = new FormUrlEncodedContent([
            new KeyValuePair<string, string>("username", "fixture"),
            new KeyValuePair<string, string>("password", "fixture"),
        ]);
        using var result = await http.PostAsync($"http://127.0.0.1:{port}/send", content)
            .WaitAsync(TimeSpan.FromSeconds(10));

        await server.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(status, (int)result.StatusCode);
        Assert.Equal("/must-not-be-followed", result.Headers.Location?.ToString());
        // Exactly one request reached the "provider": the redirect target was never contacted.
        Assert.Equal(1, requests);
    }

    private static async Task ReadPostAsync(NetworkStream stream, CancellationToken ct)
    {
        using var request = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        Assert.StartsWith("POST ", await request.ReadLineAsync(ct));
        var contentLength = 0;
        while (await request.ReadLineAsync(ct) is { Length: > 0 } header)
        {
            const string length = "Content-Length:";
            if (header.StartsWith(length, StringComparison.OrdinalIgnoreCase))
            {
                contentLength = int.Parse(header[length.Length..].Trim());
            }
        }

        Assert.True(contentLength > 0);
        await request.ReadBlockAsync(new char[contentLength], ct);
    }
}
