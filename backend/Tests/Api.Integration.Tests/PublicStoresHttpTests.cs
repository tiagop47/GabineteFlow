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

/// <summary>HTTP boundary of GET /api/public/booking/stores: anonymous, rate-limited like the other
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
            new() { BaseAddress = new("https://localhost"), AllowAutoRedirect = false }
        );

        using var response = await client.GetAsync("/api/public/booking/stores");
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
            using var client = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
            using var response = await client.GetAsync("/api/public/booking/stores");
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
            using var client = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
            using var response = await client.GetAsync("/api/public/booking/stores");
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
            using var client = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
            using var response = await client.GetAsync("/api/public/booking/stores");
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

    private static WebApplicationFactory<Program> Public(
        ControllerTests.ControllerFactory root,
        Mock<IOnlineBookingRepository> booking,
        Mock<IPublicStoreDirectory> stores,
        Mock<IOrganizationModules> modules
    ) =>
        root.WithWebHostBuilder(builder =>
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
