using System.Net;
using System.Text;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Tests.Fakes;

namespace GabineteFlow.Admin.Tests.Services;

public sealed class USenditAuthenticationTests
{
    [Theory]
    [InlineData("0", "0", true, 0)]
    [InlineData("SUCCESS", "2", true, 2)]
    [InlineData("1", "2", false, null)]
    [InlineData("USER_UNKNOWN", "2", false, null)]
    [InlineData("2", "2", false, null)]
    [InlineData("3", "2", false, null)]
    [InlineData("0", "-1", false, null)]
    [InlineData("0", "not-a-balance", false, null)]
    public async Task Authentication_requires_success_and_a_valid_balance(
        string status,
        string balance,
        bool expected,
        int? credits
    )
    {
        var handler = new ProbeHandler(
            $"""
            <AuthenticateResult xmlns="https://www.usendit.pt/">
                <AuthenticateResultStatus>{status}</AuthenticateResultStatus>
                <UserCredits>{balance}</UserCredits>
            </AuthenticateResult>
            """
        );
        var service = Service(handler);

        var result = await service.TestUSenditIntegrationAsync(Request(), default);

        Assert.Equal(expected, result.Success);
        Assert.Equal(credits, result.UserCredits);
        Assert.Equal(HttpMethod.Post, handler.Method);
        Assert.Equal("https://apitest.usendit.pt/v2/remoteusendit.asmx/AuthenticateUser", handler.Uri);
        Assert.Contains("username=subuser&password=test-password", handler.Body);
        Assert.DoesNotContain("test-password", result.Message);
    }

    [Theory]
    [InlineData("<AuthenticateResult><UserCredits>2</UserCredits></AuthenticateResult>")]
    [InlineData(
        "<AuthenticateResult><AuthenticateResultStatus>0</AuthenticateResultStatus></AuthenticateResult>"
    )]
    [InlineData(
        "<AuthenticateResult><AuthenticateResultStatus>0</AuthenticateResultStatus><AuthenticateResultStatus>1</AuthenticateResultStatus><UserCredits>2</UserCredits></AuthenticateResult>"
    )]
    [InlineData("<html>unrecognized</html>")]
    [InlineData("broken XML test-password")]
    public async Task Unexpected_provider_response_does_not_confirm_credentials(string response)
    {
        var result = await Service(new ProbeHandler(response))
            .TestUSenditIntegrationAsync(Request(), default);
        Assert.False(result.Success);
        Assert.Null(result.UserCredits);
        Assert.DoesNotContain("test-password", result.Message);
    }

    [Theory]
    [InlineData("Sandbox", "https://apitest.usendit.pt/v2/remoteusendit.asmx/AuthenticateUser")]
    [InlineData("Live", "https://api.usendit.pt/v2/remoteusendit.asmx/AuthenticateUser")]
    public async Task Test_credentials_always_posts_to_the_official_endpoint_for_the_selected_mode(
        string mode,
        string expectedUri
    )
    {
        var handler = new ProbeHandler(
            """
            <AuthenticateResult xmlns="https://www.usendit.pt/">
                <AuthenticateResultStatus>0</AuthenticateResultStatus>
                <UserCredits>5</UserCredits>
            </AuthenticateResult>
            """
        );
        var result = await Service(handler)
            .TestUSenditIntegrationAsync(Request() with { Mode = mode }, default);
        Assert.True(result.Success);
        Assert.Equal(expectedUri, handler.Uri);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Staging")]
    public async Task Test_credentials_never_posts_when_mode_is_invalid(string mode)
    {
        var handler = new ProbeHandler("unused");
        var result = await Service(handler)
            .TestUSenditIntegrationAsync(Request() with { Mode = mode }, default);
        Assert.False(result.Success);
        Assert.Null(handler.Uri);
    }

    private static ConfigureUSenditIntegrationRequest Request()
    {
        return new ConfigureUSenditIntegrationRequest(
            "Gateway",
            "subuser",
            "test-password",
            "Empresa",
            "Sandbox",
            1,
            4,
            100,
            1000
        );
    }

    private static IntegrationAdminService Service(ProbeHandler handler)
    {
        var repository = new InMemoryAdminRepository();
        return new IntegrationAdminService(
            repository,
            repository,
            repository,
            repository,
            repository,
            TimeProvider.System,
            new ProbeFactory(handler)
        );
    }

    private sealed class ProbeFactory(ProbeHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
        {
            Assert.Equal("USenditCredentials", name);
            return new HttpClient(handler, false);
        }
    }

    private sealed class ProbeHandler(string response) : HttpMessageHandler
    {
        public string? Uri { get; private set; }
        public HttpMethod? Method { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken ct
        )
        {
            Uri = request.RequestUri!.AbsoluteUri;
            Method = request.Method;
            Body = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(response, Encoding.UTF8, "text/xml"),
            };
        }
    }
}
