using System.Net;
using System.Net.Sockets;
using System.Text;
using GabineteFlow.Communications;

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
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var requests = 0;
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            var buffer = new byte[8192];
            var read = await stream.ReadAsync(buffer);
            Assert.StartsWith("POST ", Encoding.ASCII.GetString(buffer, 0, read));
            requests++;
            var reason = status == 307 ? "Temporary Redirect" : "Permanent Redirect";
            var response =
                $"HTTP/1.1 {status} {reason}\r\nLocation: http://127.0.0.1:9/must-not-be-followed\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
            var bytes = Encoding.ASCII.GetBytes(response);
            await stream.WriteAsync(bytes);
            await stream.FlushAsync();
        });

        using var handler = CommunicationsModule.CreateResendPrimaryHandler();
        using var http = new HttpClient(handler);
        using var content = new StringContent("{}", Encoding.UTF8, "application/json");
        var result = await http.PostAsync($"http://127.0.0.1:{port}/emails", content);

        Assert.Equal(status, (int)result.StatusCode);
        Assert.Equal($"http://127.0.0.1:9/must-not-be-followed", result.Headers.Location?.ToString());
        await server.WaitAsync(TimeSpan.FromSeconds(10));
        // Exactly one request reached the "provider": the redirect target was never contacted.
        Assert.Equal(1, requests);
    }
}
