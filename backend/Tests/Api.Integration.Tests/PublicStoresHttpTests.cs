using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;

namespace GabineteFlow.Api.Integration.Tests;

/// <summary>HTTP boundary of GET /api/public/stores: anonymous, rate-limited like the other
/// public booking routes, and limited to the fields already public on /g/:slug.</summary>
public sealed class PublicStoresHttpTests
{
    private static readonly Guid Organization = Guid.NewGuid();

    [Fact]
    public async Task Stores_lists_published_fields_without_internal_data()
    {
        using var root = new ControllerTests.ControllerFactory();
        var clinicA = Guid.NewGuid();
        var clinicB = Guid.NewGuid();
        var scope = new Mock<IPublicStoreDirectory>(MockBehavior.Strict);
        scope
            .Setup(x => x.GetScopeAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PublicStoreScope(Organization, [clinicA, clinicB]));
        var booking = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        booking
            .Setup(x =>
                x.ListPublishedStoresAsync(
                    Organization,
                    It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 2),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync([
                new PublicStoreRow(
                    clinicA,
                    "loja-lousada",
                    "Loja Lousada",
                    "Rua Central, 10",
                    "4620-000",
                    "Lousada",
                    "+351 255 000 001",
                    true,
                    true
                ),
                new PublicStoreRow(
                    clinicB,
                    "loja-paredes",
                    "Loja Paredes",
                    null,
                    null,
                    "Paredes",
                    null,
                    false,
                    false
                ),
            ]);
        var modules = new Mock<IOrganizationModules>();
        modules
            .Setup(x =>
                x.HasModuleAsync(Organization, OnlineBookingModule.Code, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(true);
        using var factory = Public(root, booking, scope, modules);
        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );

        using var response = await client.GetAsync("/api/public/stores");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
        var raw = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(raw);
        var stores = document.RootElement.GetProperty("stores");
        Assert.Equal(2, stores.GetArrayLength());

        var first = stores[0];
        Assert.Equal(
            ["addressLine", "bookingEnabled", "city", "coverImageUrl", "name", "phone", "postalCode", "slug"],
            first.EnumerateObject().Select(p => p.Name).OrderBy(x => x).ToArray()
        );
        Assert.Equal("loja-lousada", first.GetProperty("slug").GetString());
        Assert.Equal("Loja Lousada", first.GetProperty("name").GetString());
        Assert.Equal("Rua Central, 10", first.GetProperty("addressLine").GetString());
        Assert.Equal("4620-000", first.GetProperty("postalCode").GetString());
        Assert.Equal("Lousada", first.GetProperty("city").GetString());
        Assert.Equal("+351 255 000 001", first.GetProperty("phone").GetString());
        Assert.Equal(
            "/api/public/booking/loja-lousada/cover",
            first.GetProperty("coverImageUrl").GetString()
        );
        Assert.True(first.GetProperty("bookingEnabled").GetBoolean());

        var second = stores[1];
        Assert.Equal(JsonValueKind.Null, second.GetProperty("coverImageUrl").ValueKind);
        Assert.False(second.GetProperty("bookingEnabled").GetBoolean());

        // The public contract never carries prices, patients or internal identifiers.
        Assert.DoesNotContain("price", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(clinicA.ToString(), raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Organization.ToString(), raw, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Stores_is_empty_without_scope_active_establishments_or_license()
    {
        using var root = new ControllerTests.ControllerFactory();
        var scope = new Mock<IPublicStoreDirectory>(MockBehavior.Strict);
        var booking = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        var modules = new Mock<IOrganizationModules>();

        // Unprovisioned installation.
        scope
            .Setup(x => x.GetScopeAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((PublicStoreScope?)null);
        using (var factory = Public(root, booking, scope, modules))
        {
            using var client = factory.CreateClient(
                new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") }
            );
            using var response = await client.GetAsync("/api/public/stores");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(
                0,
                (await response.Content.ReadFromJsonAsync<JsonElement>())
                    .GetProperty("stores")
                    .GetArrayLength()
            );
        }

        // No active establishment.
        scope
            .Setup(x => x.GetScopeAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PublicStoreScope(Organization, []));
        using (var factory = Public(root, booking, scope, modules))
        {
            using var client = factory.CreateClient(
                new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") }
            );
            using var response = await client.GetAsync("/api/public/stores");
            Assert.Equal(
                0,
                (await response.Content.ReadFromJsonAsync<JsonElement>())
                    .GetProperty("stores")
                    .GetArrayLength()
            );
        }

        // Module not licensed: the repository is never queried.
        var clinic = Guid.NewGuid();
        scope
            .Setup(x => x.GetScopeAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PublicStoreScope(Organization, [clinic]));
        modules
            .Setup(x =>
                x.HasModuleAsync(Organization, OnlineBookingModule.Code, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(false);
        using (var factory = Public(root, booking, scope, modules))
        {
            using var client = factory.CreateClient(
                new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") }
            );
            using var response = await client.GetAsync("/api/public/stores");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(
                0,
                (await response.Content.ReadFromJsonAsync<JsonElement>())
                    .GetProperty("stores")
                    .GetArrayLength()
            );
        }

        booking.Verify(
            x =>
                x.ListPublishedStoresAsync(
                    It.IsAny<Guid>(),
                    It.IsAny<IReadOnlyCollection<Guid>>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
        scope.Verify(x => x.GetScopeAsync(It.IsAny<CancellationToken>()), Times.Exactly(3));
    }

    [Fact]
    public async Task Stores_route_does_not_shadow_a_clinic_named_stores()
    {
        using var root = new ControllerTests.ControllerFactory();
        const string slug = "stores";
        var clinic = Guid.NewGuid();
        var booking = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        booking
            .Setup(x => x.FindPublicPageBySlugAsync(slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PublicBookingTarget(clinic, Organization));
        booking
            .Setup(x => x.GetEnabledHomeAsync(clinic, slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PublicHomeContent("Gabinete", "Europe/Lisbon", null, null, [], [], []));
        var scope = new Mock<IPublicStoreDirectory>(MockBehavior.Strict);
        scope
            .Setup(x => x.GetScopeAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((PublicStoreScope?)null);
        scope.Setup(x => x.IsActiveAsync(clinic, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var modules = new Mock<IOrganizationModules>();
        modules
            .Setup(x =>
                x.HasModuleAsync(Organization, OnlineBookingModule.Code, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(true);
        using var factory = Public(root, booking, scope, modules);
        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") }
        );

        using var home = await client.GetAsync($"/api/public/booking/{slug}/home");
        Assert.Equal(HttpStatusCode.OK, home.StatusCode);
        Assert.Equal(
            slug,
            (await home.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("slug").GetString()
        );
    }

    [Fact]
    public async Task Home_still_answers_when_the_store_directory_fails()
    {
        using var root = new ControllerTests.ControllerFactory();
        const string slug = "loja";
        var clinic = Guid.NewGuid();
        var booking = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        booking
            .Setup(x => x.FindPublicPageBySlugAsync(slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PublicBookingTarget(clinic, Organization));
        booking
            .Setup(x => x.GetEnabledHomeAsync(clinic, slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PublicHomeContent("Gabinete", "Europe/Lisbon", null, null, [], [], []));
        var scope = new Mock<IPublicStoreDirectory>(MockBehavior.Strict);
        scope
            .Setup(x => x.GetScopeAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("directory unavailable"));
        scope.Setup(x => x.IsActiveAsync(clinic, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var modules = new Mock<IOrganizationModules>();
        modules
            .Setup(x =>
                x.HasModuleAsync(Organization, OnlineBookingModule.Code, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(true);
        using var factory = Public(root, booking, scope, modules);
        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") }
        );

        using var home = await client.GetAsync($"/api/public/booking/{slug}/home");
        Assert.Equal(HttpStatusCode.OK, home.StatusCode);
        var body = await home.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(slug, body.GetProperty("slug").GetString());
        Assert.False(body.GetProperty("hasOtherStores").GetBoolean());
    }

    [Theory]
    [InlineData("Empresa publicada")]
    [InlineData(null)]
    public async Task PublicBooking_company_home_returns_public_zones_and_company_name(string? companyName)
    {
        using var root = new ControllerTests.ControllerFactory();
        var clinic = Guid.NewGuid();
        var otherClinic = Guid.NewGuid();
        var directory = new Mock<IPublicStoreDirectory>(MockBehavior.Strict);
        directory
            .Setup(x => x.GetScopeAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PublicStoreScope(Organization, [clinic, otherClinic], companyName));
        var repository = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        repository
            .Setup(x =>
                x.ListPublishedStoresAsync(
                    Organization,
                    It.Is<IReadOnlyCollection<Guid>>(ids =>
                        ids.Count == 2 && ids.Contains(clinic) && ids.Contains(otherClinic)
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync([
                new PublicStoreRow(clinic, "norte", "Norte", null, null, null, null, false, true),
                new PublicStoreRow(otherClinic, "sul", "Sul", null, null, null, null, false, false),
            ]);
        repository
            .Setup(x => x.GetEnabledHomeAsync(clinic, "norte", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PublicHomeContent("Norte", "Europe/Lisbon", null, null, [], [], []));
        repository
            .Setup(x => x.GetEnabledHomeAsync(otherClinic, "sul", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PublicHomeContent("Sul", "Europe/Lisbon", null, null, [], [], [], false));
        var modules = new Mock<IOrganizationModules>(MockBehavior.Strict);
        modules
            .Setup(x =>
                x.HasModuleAsync(Organization, OnlineBookingModule.Code, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(true);
        using var factory = Public(root, repository, directory, modules);
        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") }
        );
        using var response = await client.GetAsync("/api/public/home");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
        var body = await response.Content.ReadFromJsonAsync<PublicCompanyHomePage>();
        Assert.Equal(companyName ?? "Norte", body!.CompanyName);
        Assert.Equal(["norte", "sul"], body.Zones.Select(zone => zone.Slug));
        Assert.All(body.Zones, zone => Assert.True(zone.HasOtherStores));
        Assert.True(body.Zones[1].BookingPaused);
        repository.VerifyAll();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task PublicBooking_company_home_fails_closed_without_scope_active_clinics_or_license(
        int scenario
    )
    {
        using var root = new ControllerTests.ControllerFactory();
        var directory = new Mock<IPublicStoreDirectory>(MockBehavior.Strict);
        directory
            .Setup(x => x.GetScopeAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                scenario == 0
                    ? null
                    : new PublicStoreScope(
                        Organization,
                        scenario == 1 ? [] : [Guid.NewGuid()],
                        "Private company"
                    )
            );
        var repository = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        var modules = new Mock<IOrganizationModules>();
        using var factory = Public(root, repository, directory, modules);
        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") }
        );
        using var response = await client.GetAsync("/api/public/home");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
        var body = await response.Content.ReadFromJsonAsync<PublicCompanyHomePage>();
        Assert.Equal("", body!.CompanyName);
        Assert.Empty(body.Zones);
        repository.VerifyNoOtherCalls();
    }

    private static WebApplicationFactory<Program> Public(
        ControllerTests.ControllerFactory root,
        Mock<IOnlineBookingRepository> booking,
        Mock<IPublicStoreDirectory> stores,
        Mock<IOrganizationModules> modules
    )
    {
        return root.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IOnlineBookingRepository>();
                services.AddSingleton(booking.Object);
                services.RemoveAll<IPublicStoreDirectory>();
                services.AddSingleton(stores.Object);
                services.RemoveAll<IOrganizationModules>();
                services.AddSingleton(modules.Object);
            })
        );
    }
}
