using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using GabineteFlow.Api.Middleware;
using GabineteFlow.Api.PatientPortal;
using GabineteFlow.Application.Abstractions;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace GabineteFlow.Api.Integration.Tests;

/// <summary>Sweeps every write endpoint the API actually maps, so a new controller is covered without being listed
/// here. Real routing, CSRF, JSON options and middleware; the repository is a strict mock and there is no database,
/// so a request that gets past the HTTP boundary fails the test instead of being answered.</summary>
public sealed class RequestBoundarySweepTests(ITestOutputHelper output)
{
    private sealed record WriteEndpoint(
        HttpMethod Method,
        string Path,
        bool HasBody,
        bool UsesPatientPortal = false
    )
    {
        public override string ToString()
        {
            return $"{Method} {Path}";
        }
    }

    // Shapes no request DTO accepts. "[]" and "null" are left out: a list or an optional body may be legitimate.
    private static readonly (string Name, string Body)[] UnacceptableBodies =
    [
        ("JSON truncado", "{"),
        ("texto em vez de objeto", "\"texto\""),
        ("campo desconhecido", "{\"__inesperado\":true}"),
        (
            "aninhamento excessivo",
            string.Concat(Enumerable.Repeat("{\"a\":", 200)) + "1" + new string('}', 200)
        ),
    ];

    [Fact]
    public async Task Every_write_endpoint_refuses_a_body_above_the_limit_before_reading_it()
    {
        using var factory = new ControllerTests.ControllerFactory();
        using var client = factory.Client();
        var endpoints = WriteEndpoints(factory.Services);
        output.WriteLine($"{endpoints.Count} endpoints de escrita");
        Assert.NotEmpty(endpoints);
        var token = await CsrfToken(client);
        var failures = new List<string>();
        foreach (var endpoint in endpoints)
        {
            var oversized = "{\"x\":\"" + new string('a', (int)RequestBodyLimitMiddleware.MaxBytes) + "\"}";
            using var response = await Send(client, token, endpoint, oversized);
            if (response.StatusCode != HttpStatusCode.RequestEntityTooLarge)
            {
                failures.Add($"{endpoint}: {(int)response.StatusCode}");
            }
        }

        Assert.True(failures.Count == 0, "Sem 413:\n" + string.Join('\n', failures));
        factory.Repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Every_endpoint_with_a_body_answers_400_to_unacceptable_json_without_business_calls()
    {
        using var root = new ControllerTests.ControllerFactory();
        using var portalFactory = root.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.PostConfigure<CookieAuthenticationOptions>(
                    PatientPortalSession.Scheme,
                    options => options.ForwardAuthenticate = "Test"
                );
                // The tablet signing session is isolated the same way: its own cookie scheme.
                services.PostConfigure<CookieAuthenticationOptions>(
                    Signing.SigningSession.Scheme,
                    options => options.ForwardAuthenticate = "Test"
                );
            })
        );
        var endpoints = WriteEndpoints(root.Services).Where(x => x.HasBody).ToList();
        output.WriteLine($"{endpoints.Count} endpoints com corpo");
        Assert.NotEmpty(endpoints);
        var failures = new List<string>();
        foreach (var endpoint in endpoints)
        {
            using var client = endpoint.UsesPatientPortal
                ? portalFactory.CreateClient(
                    new WebApplicationFactoryClientOptions
                    {
                        BaseAddress = new Uri("https://localhost"),
                        AllowAutoRedirect = false,
                    }
                )
                : root.Client();
            if (endpoint.UsesPatientPortal)
            {
                client.DefaultRequestHeaders.Add("X-Test-Role", IPatientPortalIdentity.Role);
                client.DefaultRequestHeaders.Add(
                    "X-Test-Identity",
                    $"portal-sweep-{endpoint.Method}-{endpoint.Path}"
                );
            }

            var token = await CsrfToken(client);
            foreach (var (name, body) in UnacceptableBodies)
            {
                using var response = await Send(client, token, endpoint, body);
                if (response.StatusCode != HttpStatusCode.BadRequest)
                {
                    failures.Add($"{endpoint} ({name}): {(int)response.StatusCode}");
                }
            }
        }

        Assert.True(failures.Count == 0, "Sem 400:\n" + string.Join('\n', failures));
        root.Repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task A_body_at_the_limit_is_not_refused_for_its_size()
    {
        using var factory = new ControllerTests.ControllerFactory();
        using var client = factory.Client();
        var prefix = "{\"__inesperado\":\"";
        var body =
            prefix + new string('a', (int)RequestBodyLimitMiddleware.MaxBytes - prefix.Length - 2) + "\"}";
        Assert.Equal(RequestBodyLimitMiddleware.MaxBytes, Encoding.UTF8.GetByteCount(body));
        using var response = await Send(
            client,
            await CsrfToken(client),
            new WriteEndpoint(HttpMethod.Post, "/api/patients", true),
            body
        );
        // Read and refused for its content, not for its size.
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static List<WriteEndpoint> WriteEndpoints(IServiceProvider services)
    {
        return services
            .GetRequiredService<IApiDescriptionGroupCollectionProvider>()
            .ApiDescriptionGroups.Items.SelectMany(x => x.Items)
            .Where(x => x.HttpMethod is "POST" or "PUT" or "PATCH" or "DELETE")
            .Select(x => new WriteEndpoint(
                new HttpMethod(x.HttpMethod!),
                "/" + FillRoute(x),
                x.ParameterDescriptions.Any(p => p.Source == BindingSource.Body),
                x.ActionDescriptor.EndpointMetadata.OfType<IAuthorizeData>()
                    .Any(a =>
                        a.AuthenticationSchemes
                            is PatientPortalSession.Scheme
                                or GabineteFlow.Api.Signing.SigningSession.Scheme
                    )
            ))
            .OrderBy(x => x.Path, StringComparer.Ordinal)
            .ThenBy(x => x.Method.Method, StringComparer.Ordinal)
            .ToList();
    }

    private static string FillRoute(ApiDescription description)
    {
        var path = description.RelativePath ?? "";
        foreach (
            var parameter in description.ParameterDescriptions.Where(p => p.Source == BindingSource.Path)
        )
        {
            var type = Nullable.GetUnderlyingType(parameter.Type) ?? parameter.Type;
            var value =
                type == typeof(Guid) ? Guid.NewGuid().ToString()
                : type == typeof(DateOnly) ? "2030-01-07"
                : type == typeof(string) ? "valor"
                : "1";
            path = path.Replace("{" + parameter.Name + "}", value, StringComparison.OrdinalIgnoreCase);
        }

        Assert.DoesNotContain("{", path);
        return path;
    }

    private static async Task<string> CsrfToken(HttpClient client)
    {
        return (await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf"))
            .GetProperty("token")
            .GetString()!;
    }

    private static Task<HttpResponseMessage> Send(
        HttpClient client,
        string token,
        WriteEndpoint endpoint,
        string body
    )
    {
        var request = new HttpRequestMessage(endpoint.Method, endpoint.Path)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("X-CSRF-TOKEN", token);
        return client.SendAsync(request);
    }
}
