using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Admin.Core.Hosting;
using GabineteFlow.Api.Middleware;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class RequestBodyLimitKestrelTests
{
    [Theory]
    [InlineData("/read", false)]
    [InlineData("/read", true)]
    [InlineData("/boundary-probe", false)]
    [InlineData("/boundary-probe", true)]
    public async Task Kestrel_enforces_the_limit_for_chunked_and_declared_bodies(string path, bool chunked)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<IPersistenceFailureClassifier, PersistenceFailureClassifier>();
        builder.Services.AddControllers().AddApplicationPart(typeof(BoundaryProbeController).Assembly);
        await using var app = builder.Build();
        app.Use(
            async (context, next) =>
            {
                Assert.Equal(chunked, context.Request.ContentLength is null);
                await next();
            }
        );
        app.UseMiddleware<ExceptionMiddleware>();
        app.UseMiddleware<RequestBodyLimitMiddleware>();
        app.MapPost(
            "/read",
            async (HttpContext context) =>
            {
                await context.Request.Body.CopyToAsync(Stream.Null);
                return Results.Ok();
            }
        );
        app.MapControllers();
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        // Kestrel counts chunk framing towards this limit too; leave room for it in the accepted case.
        foreach (var extra in chunked ? new[] { -1024, 1 } : new[] { -1024, 0, 1 })
        {
            var payload = "\"" + new string('a', (int)RequestBodyLimitMiddleware.MaxBytes - 2 + extra) + "\"";
            using var request = new HttpRequestMessage(HttpMethod.Post, path)
            {
                Content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json"),
            };
            request.Headers.TransferEncodingChunked = chunked;
            using var response = await client.SendAsync(request);
            Assert.Equal(
                extra <= 0 ? HttpStatusCode.OK : HttpStatusCode.RequestEntityTooLarge,
                response.StatusCode
            );
            if (extra == 1)
            {
                var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
                Assert.Equal(413, problem.GetProperty("status").GetInt32());
            }
        }
    }
}

[ApiController]
[Route("boundary-probe")]
public sealed class BoundaryProbeController : ControllerBase
{
    [HttpPost]
    public IActionResult Read([FromBody] JsonElement value)
    {
        return Ok();
    }
}
