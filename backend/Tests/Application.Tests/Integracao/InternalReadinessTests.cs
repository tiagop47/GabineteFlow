using System.Net;
using GabineteFlow.Api.Middleware;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Application.Tests.Integracao;

public sealed class InternalReadinessTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public async Task Loopback_probe_checks_database_without_authentication_or_redirect()
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var builder = new ApplicationBuilder(scope.ServiceProvider);
        builder.UseInternalReadiness();
        builder.Run(http =>
        {
            http.Response.StatusCode = 418;
            return Task.CompletedTask;
        });
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Connection.RemoteIpAddress = IPAddress.Loopback;
        http.Request.Path = InternalReadiness.Path;
        http.Request.Method = "GET";
        http.Request.Scheme = "http";
        await builder.Build()(http);
        Assert.Equal(200, http.Response.StatusCode);
        Assert.False(http.User.Identity?.IsAuthenticated ?? false);
        Assert.False(http.Response.Headers.ContainsKey("Location"));
    }

    [Theory]
    [InlineData("192.0.2.10", "GET")]
    [InlineData("127.0.0.1", "POST")]
    public async Task Probe_refuses_external_peers_and_mutations(string address, string method)
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        var builder = new ApplicationBuilder(services);
        builder.UseInternalReadiness();
        var http = new DefaultHttpContext { RequestServices = services };
        http.Connection.RemoteIpAddress = IPAddress.Parse(address);
        http.Request.Headers["X-Forwarded-For"] = "127.0.0.1";
        http.Request.Path = InternalReadiness.Path;
        http.Request.Method = method;
        await builder.Build()(http);
        Assert.Equal(404, http.Response.StatusCode);
    }
}
