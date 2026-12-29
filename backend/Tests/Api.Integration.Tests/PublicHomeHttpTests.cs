using System.Net;
using System.Net.Http.Json;
using System.Text.Encodings.Web;
using System.Text.Json;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;

namespace GabineteFlow.Api.Integration.Tests;

/// <summary>HTTP boundary of the public homepage, its profile editor and the catalogue activation endpoints.
/// Real routing, policies, CSRF and JSON; repositories are strict mocks (no database), so a request that should
/// have been refused before the business layer fails the test.</summary>
public sealed class PublicHomeHttpTests
{
    private const string Slug = "gabinete";

    // ---- Profile (staff side) -------------------------------------------------------------------------------

    [Fact]
    public async Task Profile_requires_a_session()
    {
        using var root = new ControllerTests.ControllerFactory();
        var booking = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        using var factory = Staff(root, booking)
            .WithWebHostBuilder(builder =>
                builder.ConfigureTestServices(services =>
                {
                    services
                        .AddAuthentication()
                        .AddScheme<AuthenticationSchemeOptions, NoSession>("NoSession", _ => { });
                    services.PostConfigure<AuthenticationOptions>(o =>
                    {
                        o.DefaultAuthenticateScheme = "NoSession";
                        o.DefaultChallengeScheme = "NoSession";
                        o.DefaultForbidScheme = "NoSession";
                    });
                })
            );
        using var client = Client(factory);
        using var get = await client.GetAsync("/api/online-booking/profile");
        Assert.Equal(HttpStatusCode.Unauthorized, get.StatusCode);
        booking.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("Reception", true)]
    [InlineData("Practitioner", true)]
    [InlineData("Employee", true)]
    [InlineData("Admin", false)]
    public async Task Profile_is_forbidden_to_non_admins_and_without_licence(string role, bool licensed)
    {
        using var root = new ControllerTests.ControllerFactory();
        var booking = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        using var factory = Staff(root, booking, role, licensed);
        using var client = Client(factory, role);
        using var get = await client.GetAsync("/api/online-booking/profile");
        Assert.Equal(HttpStatusCode.Forbidden, get.StatusCode);
        using var put = await Put(client, "/api/online-booking/profile", Profile(0));
        Assert.Equal(HttpStatusCode.Forbidden, put.StatusCode);
        booking.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Profile_get_before_first_save_returns_defaults_with_no_store()
    {
        using var root = new ControllerTests.ControllerFactory();
        var booking = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        booking
            .Setup(x => x.GetProfileAsync(root.ClinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((PublicProfile?)null);
        booking
            .Setup(x => x.HasCoverPhotoAsync(root.ClinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        using var factory = Staff(root, booking);
        using var client = Client(factory);
        using var get = await client.GetAsync("/api/online-booking/profile");
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.True(get.Headers.CacheControl!.NoStore);
        var view = await get.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, view.GetProperty("version").GetInt32());
        Assert.Equal(JsonValueKind.Null, view.GetProperty("tagline").ValueKind);
        Assert.Equal(0, view.GetProperty("highlights").GetArrayLength());
        Assert.True(view.GetProperty("showServices").GetBoolean());
        Assert.True(view.GetProperty("showTeam").GetBoolean());
        Assert.False(view.GetProperty("showEquipment").GetBoolean());
        Assert.True(view.GetProperty("showContacts").GetBoolean());
    }

    [Fact]
    public async Task Profile_put_requires_csrf_rejects_stale_and_invalid_and_saves_only_this_clinic()
    {
        using var root = new ControllerTests.ControllerFactory();
        var booking = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        var existing = new PublicProfile(root.ClinicId);
        existing.Update("Antes", null, null, null, null, null, null, null, [], true, true, false, true);
        booking
            .Setup(x => x.GetProfileAsync(root.ClinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(existing);
        booking
            .Setup(x => x.HasCoverPhotoAsync(root.ClinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        booking
            .Setup(x =>
                x.SaveProfileAsync(
                    existing,
                    false,
                    new ClinicContext(root.ClinicId, "actor"),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(Task.CompletedTask);
        using var factory = Staff(root, booking);
        using var client = Client(factory);

        using var noCsrf = await client.PutAsJsonAsync("/api/online-booking/profile", Profile(1));
        Assert.Equal(HttpStatusCode.BadRequest, noCsrf.StatusCode);

        using var stale = await Put(client, "/api/online-booking/profile", Profile(0));
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);

        using var invalidPhone = await Put(
            client,
            "/api/online-booking/profile",
            Profile(1) with
            {
                Phone = "ligue-me",
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, invalidPhone.StatusCode);
        using var tooMany = await Put(
            client,
            "/api/online-booking/profile",
            Profile(1) with
            {
                Highlights = ["1", "2", "3", "4", "5", "6", "7"],
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        using var badEmail = await Put(
            client,
            "/api/online-booking/profile",
            Profile(1) with
            {
                Email = "sem-arroba",
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, badEmail.StatusCode);
        booking.Verify(
            x =>
                x.SaveProfileAsync(
                    It.IsAny<PublicProfile>(),
                    It.IsAny<bool>(),
                    It.IsAny<ClinicContext>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );

        using var ok = await Put(client, "/api/online-booking/profile", Profile(1));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.True(ok.Headers.CacheControl!.NoStore);
        var saved = await ok.Content.ReadFromJsonAsync<PublicProfileView>();
        Assert.Equal(2, saved!.Version);
        Assert.Equal("Cuidamos de si", saved.Tagline);
        Assert.Equal(["Estacionamento"], saved.Highlights);
        booking.Verify(
            x =>
                x.SaveProfileAsync(
                    existing,
                    false,
                    new ClinicContext(root.ClinicId, "actor"),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task Profile_first_save_uses_version_zero()
    {
        using var root = new ControllerTests.ControllerFactory();
        var booking = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        booking
            .Setup(x => x.GetProfileAsync(root.ClinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((PublicProfile?)null);
        booking
            .Setup(x => x.HasCoverPhotoAsync(root.ClinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        booking
            .Setup(x =>
                x.SaveProfileAsync(
                    It.Is<PublicProfile>(p => p.ClinicId == root.ClinicId),
                    true,
                    new ClinicContext(root.ClinicId, "actor"),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(Task.CompletedTask);
        using var factory = Staff(root, booking);
        using var client = Client(factory);
        using var first = await Put(client, "/api/online-booking/profile", Profile(0));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(1, (await first.Content.ReadFromJsonAsync<PublicProfileView>())!.Version);
    }

    [Theory]
    [InlineData("version")]
    [InlineData("showServices")]
    [InlineData("showTeam")]
    [InlineData("showEquipment")]
    [InlineData("showContacts")]
    public async Task Profile_rejects_missing_required_fields_without_creating_a_profile(string field)
    {
        using var root = new ControllerTests.ControllerFactory();
        var booking = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        using var factory = Staff(root, booking);
        using var client = Client(factory);
        var body = JsonSerializer.SerializeToNode(Profile(0), JsonSerializerOptions.Web)!.AsObject();
        Assert.True(body.Remove(field));

        using var response = await Put(client, "/api/online-booking/profile", body);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        booking.VerifyNoOtherCalls();
    }

    // ---- Public homepage -------------------------------------------------------------------------------------

    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public async Task Home_answers_404_for_unknown_disabled_or_unlicensed_addresses(
        bool known,
        bool enabled,
        bool licensed
    )
    {
        using var root = new ControllerTests.ControllerFactory();
        var booking = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        booking
            .Setup(x => x.FindPublicPageBySlugAsync(Slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync(known ? new PublicBookingTarget(root.ClinicId, root.ClinicId) : null);
        booking
            .Setup(x => x.GetEnabledHomeAsync(root.ClinicId, Slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync((PublicHomeContent?)null);
        using var factory = Public(root, booking, licensed);
        using var client = Client(factory);
        using var response = await client.GetAsync($"/api/public/booking/{Slug}/home");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        booking.Verify(
            x => x.GetEnabledHomeAsync(root.ClinicId, Slug, It.IsAny<CancellationToken>()),
            known && !enabled && licensed ? Times.Once() : Times.Never()
        );
    }

    [Fact]
    public async Task Home_rejects_the_old_slug_if_it_changes_after_resolution()
    {
        using var root = new ControllerTests.ControllerFactory();
        const string newSlug = "novo-gabinete";
        var profile = new PublicProfile(root.ClinicId);
        profile.Update(
            "Novo conteúdo",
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
            true
        );
        var (booking, _) = HomeRepository(root.ClinicId, profile, slug: newSlug);
        booking
            .Setup(x => x.FindPublicPageBySlugAsync(Slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PublicBookingTarget(root.ClinicId, root.ClinicId));
        booking
            .Setup(x => x.GetEnabledHomeAsync(root.ClinicId, Slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync((PublicHomeContent?)null);
        using var factory = Public(root, booking);
        using var client = Client(factory);

        using var oldAddress = await client.GetAsync($"/api/public/booking/{Slug}/home");
        Assert.Equal(HttpStatusCode.NotFound, oldAddress.StatusCode);
        booking.Verify(
            x => x.GetEnabledHomeAsync(root.ClinicId, Slug, It.IsAny<CancellationToken>()),
            Times.Once
        );
        var home = await client.GetFromJsonAsync<PublicHomePage>($"/api/public/booking/{newSlug}/home");
        Assert.Equal(newSlug, home!.Slug);
        Assert.Equal("Novo conteúdo", home.Tagline);
    }

    [Fact]
    public async Task Settings_preserve_an_existing_inactive_selection_but_reject_a_new_inactive_selection()
    {
        using var root = new ControllerTests.ControllerFactory();
        var existing = Guid.NewGuid();
        var added = Guid.NewGuid();
        var settings = new OnlineBookingSettings(root.ClinicId, Slug);
        settings.Update(true, Slug, 0, 30, [existing], null);
        var booking = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        booking
            .Setup(x => x.GetSettingsAsync(root.ClinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        booking
            .Setup(x =>
                x.ListServicesAsync(
                    root.ClinicId,
                    It.IsAny<IReadOnlyList<Guid>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync([]);
        booking
            .Setup(x =>
                x.SaveSettingsAsync(
                    settings,
                    false,
                    new ClinicContext(root.ClinicId, "actor"),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(Task.CompletedTask);
        using var factory = Staff(root, booking);
        using var client = Client(factory);
        var disable = new SaveOnlineBookingSettings(
            false,
            Slug,
            0,
            30,
            [existing],
            null,
            settings.Version,
            ""
        );

        using var rejected = await Put(
            client,
            "/api/online-booking/settings",
            disable with
            {
                ServiceIds = [existing, added],
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.True(settings.Enabled);
        Assert.Equal(disable.Version, settings.Version);
        booking.Verify(
            x =>
                x.ListServicesAsync(
                    root.ClinicId,
                    It.Is<IReadOnlyList<Guid>>(ids => ids.SequenceEqual(new[] { added })),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );

        using var response = await Put(client, "/api/online-booking/settings", disable);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var saved = await response.Content.ReadFromJsonAsync<OnlineBookingSettingsView>();
        Assert.False(saved!.Enabled);
        Assert.Equal([existing], saved.ServiceIds);
    }

    [Fact]
    public async Task Staff_password_change_is_required_for_private_api_and_does_not_block_public_home()
    {
        using var root = new ControllerTests.ControllerFactory();
        var (booking, _) = HomeRepository(root.ClinicId, null);
        using var factory = Public(root, booking);
        using var client = Client(factory);
        client.DefaultRequestHeaders.Add("X-Test-Must-Change-Password", "true");

        using var home = await client.GetAsync($"/api/public/booking/{Slug}/home");
        Assert.Equal(HttpStatusCode.OK, home.StatusCode);
        using var staff = await client.GetAsync("/api/services/page");
        Assert.Equal(HttpStatusCode.Forbidden, staff.StatusCode);
        var error = await staff.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("password_change_required", error.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Home_returns_the_public_sections_without_prices_and_with_no_store()
    {
        using var root = new ControllerTests.ControllerFactory();
        var profile = new PublicProfile(root.ClinicId);
        profile.Update(
            "Cuidamos de si",
            "Sobre nós",
            "Rua A 1",
            "8000-001",
            "Faro",
            "+351 289 000 000",
            "geral@example.invalid",
            "Seg-Sex 9h-19h",
            ["Estacionamento"],
            true,
            true,
            true,
            true
        );
        var (booking, ids) = HomeRepository(root.ClinicId, profile);
        using var factory = Public(root, booking);
        using var client = Client(factory);
        using var response = await client.GetAsync($"/api/public/booking/{Slug}/home");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
        var raw = await response.Content.ReadAsStringAsync();
        var home = JsonDocument.Parse(raw).RootElement;
        Assert.Equal("Gabinete", home.GetProperty("clinicName").GetString());
        Assert.Equal(Slug, home.GetProperty("slug").GetString());
        Assert.Equal("Europe/Lisbon", home.GetProperty("timeZone").GetString());
        Assert.Equal("Bem-vindo", home.GetProperty("intro").GetString());
        Assert.Equal("Faro", home.GetProperty("contacts").GetProperty("city").GetString());
        var service = Assert.Single(home.GetProperty("services").EnumerateArray());
        Assert.Equal(ids.Service, service.GetProperty("id").GetGuid());
        Assert.Equal("Dermatologia", service.GetProperty("category").GetString());
        Assert.Equal(
            ids.Person,
            Assert.Single(home.GetProperty("team").EnumerateArray()).GetProperty("id").GetGuid()
        );
        Assert.Equal(
            ids.Machine,
            Assert.Single(home.GetProperty("equipment").EnumerateArray()).GetProperty("id").GetGuid()
        );
        Assert.True(home.GetProperty("bookingAvailable").GetBoolean());
        // The public contract never carries prices, whatever the nesting.
        Assert.DoesNotContain("price", raw, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Hidden_sections_are_removed_by_the_server_and_hidden_equipment_is_not_queried()
    {
        using var root = new ControllerTests.ControllerFactory();
        var profile = new PublicProfile(root.ClinicId);
        profile.Update(
            null,
            null,
            "Rua A 1",
            null,
            "Faro",
            "289000000",
            null,
            null,
            [],
            false,
            false,
            false,
            false
        );
        var (booking, _) = HomeRepository(root.ClinicId, profile);
        using var factory = Public(root, booking);
        using var client = Client(factory);
        var home = await client.GetFromJsonAsync<JsonElement>($"/api/public/booking/{Slug}/home");
        Assert.Equal(JsonValueKind.Null, home.GetProperty("contacts").ValueKind);
        Assert.Equal(0, home.GetProperty("services").GetArrayLength());
        Assert.Equal(0, home.GetProperty("team").GetArrayLength());
        Assert.Equal(0, home.GetProperty("equipment").GetArrayLength());
        // Hiding the lists does not change whether booking is possible.
        Assert.True(home.GetProperty("bookingAvailable").GetBoolean());
        var raw = home.GetRawText();
        Assert.DoesNotContain("Faro", raw);
        Assert.DoesNotContain("289000000", raw);
    }

    [Fact]
    public async Task Home_without_profile_uses_defaults_and_reports_booking_unavailable_without_people()
    {
        using var root = new ControllerTests.ControllerFactory();
        var (booking, _) = HomeRepository(root.ClinicId, null, false);
        using var factory = Public(root, booking);
        using var client = Client(factory);
        var home = await client.GetFromJsonAsync<JsonElement>($"/api/public/booking/{Slug}/home");
        Assert.Equal(JsonValueKind.Null, home.GetProperty("contacts").ValueKind);
        Assert.Equal(1, home.GetProperty("services").GetArrayLength());
        Assert.Equal(0, home.GetProperty("equipment").GetArrayLength());
        Assert.False(home.GetProperty("bookingAvailable").GetBoolean());
    }

    // ---- Catalogue activation --------------------------------------------------------------------------------

    [Theory]
    [InlineData("services", false)]
    [InlineData("services", true)]
    [InlineData("catalog-types", false)]
    [InlineData("catalog-types", true)]
    public async Task Change_active_rejects_missing_fields_before_attempting_a_write(
        string resource,
        bool omitVersion
    )
    {
        using var factory = new ControllerTests.ControllerFactory();
        using var client = factory.Client();
        object body = omitVersion ? new { active = false } : new { version = 1 };

        using var response = await Put(client, $"/api/{resource}/{Guid.NewGuid()}/active", body);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        factory.Repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Service_activation_is_admin_only_scoped_to_the_clinic_and_versioned()
    {
        using var factory = new ControllerTests.ControllerFactory();
        var id = Guid.NewGuid();
        var other = Guid.NewGuid();
        var entity = new Service(factory.ClinicId, "Consulta", 30, 25);
        entity.Deactivate();
        var context = new ClinicContext(factory.ClinicId, "actor");
        factory
            .Repository.Setup(r =>
                r.SetServiceActiveAsync(
                    context,
                    id,
                    new ChangeActive(false, 1),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(entity);
        factory
            .Repository.Setup(r =>
                r.SetServiceActiveAsync(
                    context,
                    id,
                    new ChangeActive(false, 9),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new StaleVersionException());
        factory
            .Repository.Setup(r =>
                r.SetServiceActiveAsync(
                    context,
                    other,
                    It.IsAny<ChangeActive>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new NotFoundException());
        factory
            .Repository.Setup(r =>
                r.SetServiceActiveAsync(context, id, new ChangeActive(true, 2), It.IsAny<CancellationToken>())
            )
            .ThrowsAsync(
                new DomainException("A máquina selecionada não existe neste gabinete ou está desativada.")
            );
        using var client = factory.Client();

        using var ok = await Put(client, $"/api/services/{id}/active", new ChangeActive(false, 1));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var view = await ok.Content.ReadFromJsonAsync<ServiceView>();
        Assert.False(view!.Active);
        Assert.Equal(2, view.Version);
        Assert.Equal(
            HttpStatusCode.PreconditionFailed,
            (await Put(client, $"/api/services/{id}/active", new ChangeActive(false, 9))).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await Put(client, $"/api/services/{other}/active", new ChangeActive(true, 1))).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await Put(client, $"/api/services/{id}/active", new ChangeActive(true, 2))).StatusCode
        );
        using var noCsrf = await client.PutAsJsonAsync(
            $"/api/services/{id}/active",
            new ChangeActive(false, 1)
        );
        Assert.Equal(HttpStatusCode.BadRequest, noCsrf.StatusCode);

        client.DefaultRequestHeaders.Remove("X-Test-Role");
        client.DefaultRequestHeaders.Add("X-Test-Role", "Reception");
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await Put(client, $"/api/services/{id}/active", new ChangeActive(false, 1))).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await Put(client, $"/api/catalog-types/{id}/active", new ChangeActive(false, 1))).StatusCode
        );
        factory.Repository.Verify(
            r =>
                r.SetServiceActiveAsync(
                    context,
                    id,
                    new ChangeActive(false, 1),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Theory]
    [InlineData("active", true)]
    [InlineData("inactive", false)]
    [InlineData("all", null)]
    [InlineData(null, null)]
    public async Task Service_page_filters_by_status(string? status, bool? active)
    {
        using var factory = new ControllerTests.ControllerFactory();
        factory
            .Repository.Setup(r =>
                r.ServicesPageAsync(factory.ClinicId, "", 1, 10, active, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(new PagedResult<ServiceView>([], 1, 10, 0));
        using var client = factory.Client();
        var url = status is null ? "/api/services/page" : $"/api/services/page?status={status}";
        using var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var invalid = await client.GetAsync("/api/services/page?status=apagados");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    [Fact]
    public async Task Catalog_type_archive_returns_the_active_state_and_rejects_stale_versions()
    {
        using var factory = new ControllerTests.ControllerFactory();
        var type = new CatalogType(factory.ClinicId, "Service", "Laser");
        type.SetActive(false);
        var context = new ClinicContext(factory.ClinicId, "actor");
        factory
            .Repository.Setup(r =>
                r.SetCatalogTypeActiveAsync(
                    context,
                    type.Id,
                    new ChangeActive(false, 1),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(type);
        factory
            .Repository.Setup(r =>
                r.SetCatalogTypeActiveAsync(
                    context,
                    type.Id,
                    new ChangeActive(false, 5),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new StaleVersionException());
        using var client = factory.Client();
        using var ok = await Put(client, $"/api/catalog-types/{type.Id}/active", new ChangeActive(false, 1));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var view = await ok.Content.ReadFromJsonAsync<CatalogTypeView>();
        Assert.False(view!.Active);
        Assert.Equal(2, view.Version);
        Assert.Equal(
            HttpStatusCode.PreconditionFailed,
            (await Put(client, $"/api/catalog-types/{type.Id}/active", new ChangeActive(false, 5))).StatusCode
        );
    }

    // ---- Helpers ---------------------------------------------------------------------------------------------

    private static SavePublicProfile Profile(int version)
    {
        return new SavePublicProfile(
            "Cuidamos de si",
            "Texto\ncom linhas",
            null,
            null,
            null,
            "+351 289 000 000",
            "geral@example.invalid",
            null,
            ["Estacionamento"],
            true,
            true,
            false,
            true,
            version
        );
    }

    private sealed record HomeIds(Guid Service, Guid Person, Guid Machine);

    private static (Mock<IOnlineBookingRepository>, HomeIds) HomeRepository(
        Guid clinic,
        PublicProfile? profile,
        bool bookable = true,
        string slug = Slug
    )
    {
        var ids = new HomeIds(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var booking = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        booking
            .Setup(x => x.FindPublicPageBySlugAsync(slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PublicBookingTarget(clinic, clinic));
        booking
            .Setup(x => x.GetEnabledHomeAsync(clinic, slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new PublicHomeContent(
                    "Gabinete",
                    "Europe/Lisbon",
                    "Bem-vindo",
                    profile,
                    [new PublicHomeService(ids.Service, "Consulta", 30, "Avaliação", "Dermatologia")],
                    bookable ? [new PublicPractitioner(ids.Person, "Ana")] : [],
                    [new PublicHomeEquipment(ids.Machine, "Laser", "Depilação")]
                )
            );
        return (booking, ids);
    }

    private static WebApplicationFactory<Program> Public(
        ControllerTests.ControllerFactory root,
        Mock<IOnlineBookingRepository> booking,
        bool licensed = true
    )
    {
        var modules = new Mock<IOrganizationModules>();
        modules
            .Setup(x =>
                x.HasModuleAsync(root.ClinicId, OnlineBookingModule.Code, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(licensed);
        return root.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IOnlineBookingRepository>();
                services.AddSingleton(booking.Object);
                services.RemoveAll<IOrganizationModules>();
                services.AddSingleton(modules.Object);
            })
        );
    }

    private static WebApplicationFactory<Program> Staff(
        ControllerTests.ControllerFactory root,
        Mock<IOnlineBookingRepository> booking,
        string role = "Admin",
        bool licensed = true
    )
    {
        return root.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IOnlineBookingRepository>();
                services.AddSingleton(booking.Object);
                var rights = new Mock<IEstablishmentAccessService>();
                rights
                    .Setup(x =>
                        x.ResolveContextAsync("actor", It.IsAny<Guid?>(), It.IsAny<CancellationToken>())
                    )
                    .ReturnsAsync(
                        new EstablishmentAccessResult(
                            EstablishmentAccessStatus.Authorized,
                            new EstablishmentExecutionContext(
                                root.ClinicId,
                                root.ClinicId,
                                "actor",
                                role,
                                licensed
                                    ? new HashSet<string> { "Core", "OnlineBooking" }
                                    : new HashSet<string> { "Core" }
                            )
                        )
                    );
                services.RemoveAll<IEstablishmentAccessService>();
                services.AddSingleton(rights.Object);
            })
        );
    }

    private static HttpClient Client(WebApplicationFactory<Program> factory, string role = "Admin")
    {
        var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        client.DefaultRequestHeaders.Add("X-Test-Role", role);
        return client;
    }

    private static async Task<HttpResponseMessage> Put(HttpClient client, string url, object body)
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        using var request = new HttpRequestMessage(HttpMethod.Put, url)
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        return await client.SendAsync(request);
    }

    private sealed class NoSession(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder
    ) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }
    }
}
