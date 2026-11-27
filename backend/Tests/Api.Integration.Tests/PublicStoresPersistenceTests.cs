using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

/// <summary>Real-query coverage of GET /api/public/stores: only published pages of active
/// establishments of the single installation company, with the same public fields as /g/:slug.</summary>
public sealed class PublicStoresPersistenceTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public async Task Stores_lists_only_published_pages_of_active_establishments()
    {
        var now = DateTimeOffset.UtcNow;
        // Bootstrap linked ClinicOrganizations(fixture.ClinicId -> fixture.ClinicId): the admin company
        // and its establishments reuse those identifiers.
        var organization = fixture.ClinicId;
        var paused = Guid.NewGuid();
        var unpublished = Guid.NewGuid();
        var inactive = Guid.NewGuid();

        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Clinics.AddRange(
                new Clinic(paused, "Loja Pausada"),
                new Clinic(unpublished, "Loja Escondida"),
                new Clinic(inactive, "Loja Fechada")
            );
            db.ClinicOrganizations.AddRange(
                new ClinicOrganization(paused, organization),
                new ClinicOrganization(unpublished, organization),
                new ClinicOrganization(inactive, organization)
            );

            var firstService = new Service(fixture.ClinicId, "Consulta", 30, 20);
            var closedService = new Service(inactive, "Consulta", 30, 20);
            var first = new OnlineBookingSettings(fixture.ClinicId, "loja-um");
            first.Update(true, "loja-um", 12, 30, [firstService.Id], null);
            var firstProfile = new PublicProfile(fixture.ClinicId);
            firstProfile.Update(
                null,
                null,
                "Rua Central, 10",
                "4620-000",
                "Lousada",
                "+351 255 000 001",
                null,
                null,
                [],
                true,
                true,
                false,
                true,
                true
            );
            // Published page with paused bookings: listed, bookingEnabled=false, contacts hidden.
            var second = new OnlineBookingSettings(paused, "loja-dois");
            second.Update(false, "loja-dois", 12, 30, [], null);
            var secondProfile = new PublicProfile(paused);
            secondProfile.Update(
                null,
                null,
                "Avenida Sul, 5",
                "4590-000",
                "Paredes",
                "+351 255 000 002",
                null,
                null,
                [],
                true,
                true,
                false,
                false,
                true
            );
            var hidden = new OnlineBookingSettings(unpublished, "loja-tres");
            hidden.Update(false, "loja-tres", 12, 30, [], null);
            var hiddenProfile = new PublicProfile(unpublished);
            hiddenProfile.Update(
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                [],
                true,
                true,
                false,
                true,
                false
            );
            var closed = new OnlineBookingSettings(inactive, "loja-quatro");
            closed.Update(true, "loja-quatro", 12, 30, [closedService.Id], null);
            db.AddRange(
                firstService,
                closedService,
                first,
                firstProfile,
                second,
                secondProfile,
                hidden,
                hiddenProfile,
                closed
            );
            await db.SaveChangesAsync();
        }

        await using (
            var admin = new AdminDbContext(
                new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
            )
        )
        {
            var closedEstablishment = new Establishment(
                inactive,
                organization,
                "Loja Fechada",
                "Europe/Lisbon",
                now
            );
            closedEstablishment.Deactivate();
            admin.AddRange(
                new Organization(organization, "Instalação de teste", null, null, now),
                new Establishment(fixture.ClinicId, organization, "Gabinete", "Europe/Lisbon", now),
                new Establishment(paused, organization, "Loja Pausada", "Europe/Lisbon", now),
                new Establishment(unpublished, organization, "Loja Escondida", "Europe/Lisbon", now),
                closedEstablishment
            );
            await admin.SaveChangesAsync();
        }

        using var client = fixture.Client();
        using var response = await client.GetAsync("/api/public/stores");
        var raw = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == System.Net.HttpStatusCode.OK, raw);
        Assert.True(response.Headers.CacheControl!.NoStore);
        var stores = (await response.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("stores")
            .EnumerateArray()
            .ToList();

        using var companyResponse = await client.GetAsync("/api/public/home");
        companyResponse.EnsureSuccessStatusCode();
        Assert.True(companyResponse.Headers.CacheControl!.NoStore);
        var companyHome =
            await companyResponse.Content.ReadFromJsonAsync<GabineteFlow.Application.Dtos.PublicCompanyHomePage>();
        Assert.Equal(2, companyHome!.Zones.Count);
        Assert.Equal(["loja-dois", "loja-um"], companyHome.Zones.Select(x => x.Slug).OrderBy(x => x));
        Assert.All(companyHome.Zones, zone => Assert.True(zone.HasOtherStores));
        Assert.Null(companyHome.Zones.Single(x => x.Slug == "loja-dois").Contacts);

        Assert.Equal(2, stores.Count);
        var bySlug = stores.ToDictionary(x => x.GetProperty("slug").GetString()!);
        Assert.Equal(["loja-dois", "loja-um"], bySlug.Keys.OrderBy(x => x).ToArray());

        var firstStore = bySlug["loja-um"];
        Assert.Equal(
            ["addressLine", "bookingEnabled", "city", "coverImageUrl", "name", "phone", "postalCode", "slug"],
            firstStore.EnumerateObject().Select(p => p.Name).OrderBy(x => x).ToArray()
        );
        Assert.Equal("Gabinete", firstStore.GetProperty("name").GetString());
        Assert.Equal("Rua Central, 10", firstStore.GetProperty("addressLine").GetString());
        Assert.Equal("4620-000", firstStore.GetProperty("postalCode").GetString());
        Assert.Equal("Lousada", firstStore.GetProperty("city").GetString());
        Assert.Equal("+351 255 000 001", firstStore.GetProperty("phone").GetString());
        Assert.Equal(JsonValueKind.Null, firstStore.GetProperty("coverImageUrl").ValueKind);
        Assert.True(firstStore.GetProperty("bookingEnabled").GetBoolean());

        var secondStore = bySlug["loja-dois"];
        Assert.Equal("Loja Pausada", secondStore.GetProperty("name").GetString());
        // ShowContacts=false hides every contact field; PagePublished=true keeps the page listed
        // while bookings are paused.
        Assert.Equal(JsonValueKind.Null, secondStore.GetProperty("addressLine").ValueKind);
        Assert.Equal(JsonValueKind.Null, secondStore.GetProperty("postalCode").ValueKind);
        Assert.Equal(JsonValueKind.Null, secondStore.GetProperty("city").ValueKind);
        Assert.Equal(JsonValueKind.Null, secondStore.GetProperty("phone").ValueKind);
        Assert.False(secondStore.GetProperty("bookingEnabled").GetBoolean());
    }
}
