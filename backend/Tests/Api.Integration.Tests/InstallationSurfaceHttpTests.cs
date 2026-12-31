using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Commercial;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;

namespace GabineteFlow.Api.Integration.Tests;

/// <summary>Anonymous installation branding and the staff module catalogue: both are tiny read
/// contracts pinned here so routing, headers and payload shapes cannot drift silently.</summary>
public sealed class InstallationSurfaceHttpTests
{
    private static readonly string[] LicensedModules = ["Core", "OnlineBooking"];

    [Fact]
    public async Task Branding_is_anonymous_no_store_and_reports_the_single_or_ambiguous_name()
    {
        using var root = new ControllerTests.ControllerFactory();
        var branding = new Mock<IInstallationBranding>(MockBehavior.Strict);
        branding.Setup(x => x.GetNameAsync(It.IsAny<CancellationToken>())).ReturnsAsync("Clínica Exemplo");
        using var factory = root.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IInstallationBranding>();
                services.AddSingleton(branding.Object);
            })
        );
        using var client = factory.CreateClient(
            new() { BaseAddress = new("https://localhost"), AllowAutoRedirect = false }
        );
        client.DefaultRequestHeaders.Add("X-Test-Identity", "anonymous");

        using var named = await client.GetAsync("/api/public/branding");
        Assert.Equal(HttpStatusCode.OK, named.StatusCode);
        Assert.True(named.Headers.CacheControl!.NoStore);
        var view = await named.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Clínica Exemplo", view.GetProperty("name").GetString());

        // Several companies have no single name to show before login.
        branding.Setup(x => x.GetNameAsync(It.IsAny<CancellationToken>())).ReturnsAsync((string?)null);
        using var ambiguous = await client.GetAsync("/api/public/branding");
        Assert.Equal(HttpStatusCode.OK, ambiguous.StatusCode);
        Assert.True(ambiguous.Headers.CacheControl!.NoStore);
        var empty = await ambiguous.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("name").ValueKind);
    }

    [Theory]
    [InlineData("Admin")]
    [InlineData("Reception")]
    [InlineData("Practitioner")]
    public async Task Modules_lists_every_catalog_entry_with_its_license_flag(string role)
    {
        using var root = new ControllerTests.ControllerFactory();
        using var factory = WithModules(root, role, new HashSet<string> { "Core", "OnlineBooking" });
        using var client = Client(factory, role);

        using var response = await client.GetAsync("/api/modules");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
        var modules = (await response.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();
        Assert.Equal(ModuleCatalog.All.Count, modules.Count);
        var byCode = modules.ToDictionary(x => x.GetProperty("code").GetString()!, StringComparer.Ordinal);
        Assert.Equal(ModuleCatalog.All.Count, byCode.Count);
        foreach (var module in ModuleCatalog.All)
        {
            var entry = byCode[module.Code];
            Assert.Equal(module.Name, entry.GetProperty("name").GetString());
            Assert.Equal(
                module.Dependencies.Order(StringComparer.Ordinal),
                entry
                    .GetProperty("dependencies")
                    .EnumerateArray()
                    .Select(x => x.GetString()!)
                    .Order(StringComparer.Ordinal)
            );
            Assert.Equal(
                ModuleCatalog.IsLicensed(LicensedModules, module.Code),
                entry.GetProperty("licensed").GetBoolean()
            );
        }
        Assert.True(byCode["Core"].GetProperty("licensed").GetBoolean());
        Assert.True(byCode["OnlineBooking"].GetProperty("licensed").GetBoolean());
        Assert.False(byCode["Invoicing"].GetProperty("licensed").GetBoolean());
        Assert.False(byCode["Reports"].GetProperty("licensed").GetBoolean());
    }

    [Fact]
    public async Task Modules_marks_only_core_when_the_subscription_has_no_addons()
    {
        using var root = new ControllerTests.ControllerFactory();
        using var factory = WithModules(root, "Admin", new HashSet<string> { "Core" });
        using var client = Client(factory, "Admin");

        using var response = await client.GetAsync("/api/modules");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var byCode = (await response.Content.ReadFromJsonAsync<JsonElement>())
            .EnumerateArray()
            .ToDictionary(x => x.GetProperty("code").GetString()!, StringComparer.Ordinal);
        Assert.True(byCode["Core"].GetProperty("licensed").GetBoolean());
        Assert.All(
            byCode.Values.Where(x => x.GetProperty("code").GetString() != "Core"),
            x => Assert.False(x.GetProperty("licensed").GetBoolean())
        );
    }

    [Fact]
    public async Task Modules_requires_an_authenticated_staff_member()
    {
        using var root = new ControllerTests.ControllerFactory();
        using var factory = WithModules(root, "Admin", new HashSet<string> { "Core" });
        using var client = factory.CreateClient(
            new() { BaseAddress = new("https://localhost"), AllowAutoRedirect = false }
        );
        client.DefaultRequestHeaders.Add("X-Test-Identity", "anonymous");

        using var response = await client.GetAsync("/api/modules");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private static WebApplicationFactory<Program> WithModules(
        ControllerTests.ControllerFactory root,
        string role,
        HashSet<string> modules
    )
    {
        var rights = new Mock<IEstablishmentAccessService>();
        rights
            .Setup(x => x.ResolveContextAsync("actor", It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new EstablishmentAccessResult(
                    EstablishmentAccessStatus.Authorized,
                    new(root.ClinicId, root.ClinicId, "actor", role, modules)
                )
            );
        return root.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IEstablishmentAccessService>();
                services.AddSingleton(rights.Object);
            })
        );
    }

    private static HttpClient Client(WebApplicationFactory<Program> factory, string role)
    {
        var client = factory.CreateClient(
            new() { BaseAddress = new("https://localhost"), AllowAutoRedirect = false }
        );
        client.DefaultRequestHeaders.Add("X-Test-Role", role);
        return client;
    }
}
