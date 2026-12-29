using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using GabineteFlow.Api.PatientPortal;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class PublicNewsAndPausedPageHttpTests
{
    private const string Slug = "gabinete";

    [Fact]
    public async Task News_requires_authenticated_session()
    {
        using var root = new ControllerTests.ControllerFactory();
        var news = new Mock<IPublicNewsRepository>(MockBehavior.Strict);
        using var factory = Staff(root, news)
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
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await client.GetAsync("/api/online-booking/news")).StatusCode
        );
        news.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("Reception", true)]
    [InlineData("Practitioner", true)]
    [InlineData("Employee", true)]
    [InlineData("Admin", false)]
    public async Task News_is_forbidden_to_non_admins_and_unlicensed_clinics(string role, bool licensed)
    {
        using var root = new ControllerTests.ControllerFactory();
        var news = new Mock<IPublicNewsRepository>(MockBehavior.Strict);
        using var factory = Staff(root, news, role, licensed);
        using var client = Client(factory, role);

        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await client.GetAsync("/api/online-booking/news")).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (
                await Send(
                    client,
                    HttpMethod.Post,
                    "/api/online-booking/news",
                    new { title = "A", body = "B" }
                )
            ).StatusCode
        );
        news.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task News_lifecycle_versioning_csrf_scoping_and_audit_actions_follow_contract()
    {
        using var root = new ControllerTests.ControllerFactory();
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 20, 14, 0, 0, TimeSpan.Zero));
        var stored = new Dictionary<Guid, PublicNews>();
        var auditActions = new List<string>();
        var news = new Mock<IPublicNewsRepository>(MockBehavior.Strict);
        news.Setup(x => x.ListAsync(root.ClinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => stored.Values.ToArray());
        news.Setup(x => x.GetAsync(root.ClinicId, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, Guid id, CancellationToken _) => stored.GetValueOrDefault(id));
        news.Setup(x =>
                x.AddAsync(
                    It.IsAny<PublicNews>(),
                    new ClinicContext(root.ClinicId, "actor"),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<PublicNews, ClinicContext, DateTimeOffset, CancellationToken>(
                (item, _, _, _) =>
                {
                    stored[item.Id] = item;
                    auditActions.Add("OnlineBooking.NewsCreated");
                }
            )
            .Returns(Task.CompletedTask);
        news.Setup(x =>
                x.SaveAsync(
                    It.IsAny<PublicNews>(),
                    It.IsAny<string>(),
                    new ClinicContext(root.ClinicId, "actor"),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<PublicNews, string, ClinicContext, DateTimeOffset, CancellationToken>(
                (item, action, _, _, _) =>
                {
                    stored[item.Id] = item;
                    auditActions.Add(action);
                }
            )
            .Returns(Task.CompletedTask);

        using var factory = Staff(root, news, clock: clock);
        using var client = Client(factory);

        // CSRF required on write
        using var noCsrf = await client.PostAsJsonAsync(
            "/api/online-booking/news",
            new { title = "Título", body = "Corpo" }
        );
        Assert.Equal(HttpStatusCode.BadRequest, noCsrf.StatusCode);

        // Create draft -> 201
        using var created = await Send(
            client,
            HttpMethod.Post,
            "/api/online-booking/news",
            new { title = "  Novidade 1  ", body = "  Texto com\nduas linhas  " }
        );
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.True(created.Headers.CacheControl!.NoStore);
        var draft = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = draft.GetProperty("id").GetGuid();
        Assert.Equal("Novidade 1", draft.GetProperty("title").GetString());
        Assert.Equal("Texto com\nduas linhas", draft.GetProperty("body").GetString());
        Assert.Equal("Draft", draft.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, draft.GetProperty("publishedAt").ValueKind);
        Assert.Equal(1, draft.GetProperty("version").GetInt32());

        // List returns created draft
        using var list = await client.GetAsync("/api/online-booking/news");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.True(list.Headers.CacheControl!.NoStore);
        var items = await list.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Single(items.EnumerateArray());

        // Out-of-scope id -> 404
        Assert.Equal(
            HttpStatusCode.NotFound,
            (
                await Send(
                    client,
                    HttpMethod.Put,
                    $"/api/online-booking/news/{Guid.NewGuid()}",
                    new
                    {
                        title = "X",
                        body = "Y",
                        version = 1,
                    }
                )
            ).StatusCode
        );

        // Stale version -> 412
        Assert.Equal(
            HttpStatusCode.PreconditionFailed,
            (
                await Send(
                    client,
                    HttpMethod.Put,
                    $"/api/online-booking/news/{id}",
                    new
                    {
                        title = "X",
                        body = "Y",
                        version = 99,
                    }
                )
            ).StatusCode
        );

        // Missing version -> 400
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (
                await Send(
                    client,
                    HttpMethod.Put,
                    $"/api/online-booking/news/{id}",
                    new { title = "X", body = "Y" }
                )
            ).StatusCode
        );

        // Withdraw draft -> 409
        Assert.Equal(
            HttpStatusCode.Conflict,
            (
                await Send(
                    client,
                    HttpMethod.Post,
                    $"/api/online-booking/news/{id}/withdraw",
                    new { version = 1 }
                )
            ).StatusCode
        );

        // Edit draft -> 200 (version 2)
        using var edited = await Send(
            client,
            HttpMethod.Put,
            $"/api/online-booking/news/{id}",
            new
            {
                title = "Novidade revista",
                body = "Corpo revisto",
                version = 1,
            }
        );
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        Assert.Equal(
            2,
            (await edited.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetInt32()
        );

        // Publish -> 200 with UTC clock timestamp (version 3)
        clock.Now = new DateTimeOffset(2026, 11, 20, 15, 30, 0, TimeSpan.Zero);
        using var published = await Send(
            client,
            HttpMethod.Post,
            $"/api/online-booking/news/{id}/publish",
            new { version = 2 }
        );
        Assert.Equal(HttpStatusCode.OK, published.StatusCode);
        var pubJson = await published.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Published", pubJson.GetProperty("status").GetString());
        Assert.Equal(clock.Now, pubJson.GetProperty("publishedAt").GetDateTimeOffset());
        Assert.Equal(3, pubJson.GetProperty("version").GetInt32());

        // Edit published -> 409; publish again -> 409
        Assert.Equal(
            HttpStatusCode.Conflict,
            (
                await Send(
                    client,
                    HttpMethod.Put,
                    $"/api/online-booking/news/{id}",
                    new
                    {
                        title = "Bloqueado",
                        body = "Corpo",
                        version = 3,
                    }
                )
            ).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.Conflict,
            (
                await Send(
                    client,
                    HttpMethod.Post,
                    $"/api/online-booking/news/{id}/publish",
                    new { version = 3 }
                )
            ).StatusCode
        );

        // Withdraw published -> 200 (version 4)
        using var withdrawn = await Send(
            client,
            HttpMethod.Post,
            $"/api/online-booking/news/{id}/withdraw",
            new { version = 3 }
        );
        Assert.Equal(HttpStatusCode.OK, withdrawn.StatusCode);
        Assert.Equal(
            "Withdrawn",
            (await withdrawn.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString()
        );

        // Edit withdrawn (unpublished) -> 200 (version 5)
        using var reEdited = await Send(
            client,
            HttpMethod.Put,
            $"/api/online-booking/news/{id}",
            new
            {
                title = "Retirada editada",
                body = "Novo texto",
                version = 4,
            }
        );
        Assert.Equal(HttpStatusCode.OK, reEdited.StatusCode);
        Assert.Equal(
            5,
            (await reEdited.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetInt32()
        );

        // Audit trail uses only technical action codes, never news content.
        Assert.Equal(
            [
                "OnlineBooking.NewsCreated",
                "OnlineBooking.NewsUpdated",
                "OnlineBooking.NewsPublished",
                "OnlineBooking.NewsWithdrawn",
                "OnlineBooking.NewsUpdated",
            ],
            auditActions
        );
        Assert.All(auditActions, action => Assert.DoesNotContain("Novidade", action));
    }

    [Fact]
    public async Task Profile_put_preserves_pagePublished_when_omitted_and_returns_it_in_get()
    {
        using var root = new ControllerTests.ControllerFactory();
        var booking = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        PublicProfile? stored = null;
        booking
            .Setup(x => x.GetProfileAsync(root.ClinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => stored);
        booking
            .Setup(x =>
                x.SaveProfileAsync(
                    It.IsAny<PublicProfile>(),
                    It.IsAny<bool>(),
                    new ClinicContext(root.ClinicId, "actor"),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<PublicProfile, bool, ClinicContext, CancellationToken>((p, _, _, _) => stored = p)
            .Returns(Task.CompletedTask);
        booking
            .Setup(x => x.HasCoverPhotoAsync(root.ClinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        using var factory = Staff(root, booking: booking);
        using var client = Client(factory);

        var initial = await client.GetFromJsonAsync<JsonElement>("/api/online-booking/profile");
        Assert.Equal(JsonValueKind.Null, initial.GetProperty("pagePublished").ValueKind);

        using var first = await Send(
            client,
            HttpMethod.Put,
            "/api/online-booking/profile",
            new
            {
                tagline = "Publicado",
                showServices = true,
                showTeam = true,
                showEquipment = false,
                showContacts = true,
                version = 0,
                pagePublished = true,
            }
        );
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.True(
            (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("pagePublished").GetBoolean()
        );

        // Omitting pagePublished preserves true
        using var second = await Send(
            client,
            HttpMethod.Put,
            "/api/online-booking/profile",
            new
            {
                tagline = "Ainda publicado",
                showServices = true,
                showTeam = true,
                showEquipment = false,
                showContacts = true,
                version = 1,
            }
        );
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.True(
            (await second.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("pagePublished").GetBoolean()
        );

        // Explicit false hides public home
        using var third = await Send(
            client,
            HttpMethod.Put,
            "/api/online-booking/profile",
            new
            {
                tagline = "Oculto",
                showServices = true,
                showTeam = true,
                showEquipment = false,
                showContacts = true,
                version = 2,
                pagePublished = false,
            }
        );
        Assert.Equal(HttpStatusCode.OK, third.StatusCode);
        Assert.False(
            (await third.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("pagePublished").GetBoolean()
        );
    }

    [Fact]
    public async Task Paused_published_page_serves_home_news_privacy_photos_and_portal_history_while_blocking_both_booking_write_paths()
    {
        using var root = new ControllerTests.ControllerFactory();
        var target = new PublicBookingTarget(root.ClinicId, root.ClinicId);
        var serviceId = Guid.NewGuid();
        var practitionerId = Guid.NewGuid();
        var settings = new OnlineBookingSettings(root.ClinicId, Slug);
        settings.Update(false, Slug, 0, 30, [serviceId], "Pausa temporária", "Aviso de privacidade");
        var profile = new PublicProfile(root.ClinicId);
        profile.Update(
            "Sempre consigo",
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
            true
        );
        var newer = new PublicNewsItem(
            Guid.NewGuid(),
            "Mais recente",
            "Corpo 2",
            new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero)
        );
        var older = new PublicNewsItem(
            Guid.NewGuid(),
            "Anterior",
            "Corpo 1",
            new DateTimeOffset(2026, 11, 19, 12, 0, 0, TimeSpan.Zero)
        );

        var booking = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        // Bookings are paused: FindEnabledBySlugAsync returns null!
        booking
            .Setup(x => x.FindEnabledBySlugAsync(Slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync((PublicBookingTarget?)null);
        // Public page & public access resolve because PagePublished == true!
        booking
            .Setup(x => x.FindPublicPageBySlugAsync(Slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync(target);
        booking
            .Setup(x => x.FindPublicAccessBySlugAsync(Slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync(target);
        booking
            .Setup(x => x.GetEnabledHomeAsync(root.ClinicId, Slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new PublicHomeContent(
                    "Gabinete",
                    "Europe/Lisbon",
                    settings.Intro,
                    profile,
                    [new PublicHomeService(serviceId, "Consulta", 30, null, null)],
                    [
                        new PublicPractitioner(
                            practitionerId,
                            "Ana",
                            $"/api/public/booking/{Slug}/images/{practitionerId}"
                        ),
                    ],
                    [],
                    false,
                    [newer, older]
                )
            );
        booking
            .Setup(x => x.GetSettingsAsync(root.ClinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        booking
            .Setup(x => x.GetProfileAsync(root.ClinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(profile);
        booking
            .Setup(x => x.ListBookablePractitionersAsync(root.ClinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new PublicPractitioner(
                    practitionerId,
                    "Ana",
                    $"/api/public/booking/{Slug}/images/{practitionerId}"
                ),
            ]);
        booking
            .Setup(x =>
                x.IsPublicPractitionerPhotoVisibleAsync(
                    root.ClinicId,
                    practitionerId,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(true);
        booking
            .Setup(x =>
                x.IsPublicEquipmentPhotoVisibleAsync(
                    root.ClinicId,
                    It.IsAny<Guid>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(false);
        booking
            .Setup(x =>
                x.ListPortalRequestsAsync(
                    target,
                    "portal-user",
                    1,
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                new PortalBookingRequests(
                    "Europe/Lisbon",
                    [
                        new PortalBookingRequest(
                            Guid.NewGuid(),
                            DateTimeOffset.UtcNow,
                            "Consulta",
                            "Ana",
                            PortalBookingStatus.Accepted
                        ),
                    ],
                    false
                )
            );
        booking
            .Setup(x => x.GetPortalOwnContactAsync(target, "portal-user", It.IsAny<CancellationToken>()))
            .ReturnsAsync((PortalOwnContact?)null);

        var photos = new Mock<IOnlineBookingPhotoRepository>(MockBehavior.Strict);
        var photo = new OnlineBookingPhoto(root.ClinicId, practitionerId);
        photo.Update([137, 80, 78, 71], true);
        photos
            .Setup(x => x.GetAsync(root.ClinicId, practitionerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(photo);

        var modules = new Mock<IOrganizationModules>();
        modules
            .Setup(x =>
                x.HasModuleAsync(root.ClinicId, OnlineBookingModule.Code, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(true);

        var identity = new Mock<IPatientPortalIdentity>();
        identity.Setup(x => x.IsCurrentAsync(root.ClinicId, "portal-user", "stamp")).ReturnsAsync(true);
        identity
            .Setup(x => x.RedeemLinkAsync(root.ClinicId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PatientPortalCredential("portal-user", "stamp"));

        using var factory = root.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IOnlineBookingRepository>();
                services.AddSingleton(booking.Object);
                services.RemoveAll<IOnlineBookingPhotoRepository>();
                services.AddSingleton(photos.Object);
                services.RemoveAll<IOrganizationModules>();
                services.AddSingleton(modules.Object);
                services.RemoveAll<IPatientPortalIdentity>();
                services.AddSingleton(identity.Object);
            })
        );
        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );

        // 1. Public home works when paused + published, shows news, sets bookingPaused=true & bookingAvailable=false
        using var homeResp = await client.GetAsync($"/api/public/booking/{Slug}/home");
        Assert.Equal(HttpStatusCode.OK, homeResp.StatusCode);
        Assert.True(homeResp.Headers.CacheControl!.NoStore);
        var homeRaw = await homeResp.Content.ReadAsStringAsync();
        var home = JsonDocument.Parse(homeRaw).RootElement;
        Assert.True(home.GetProperty("bookingPaused").GetBoolean());
        Assert.False(home.GetProperty("bookingAvailable").GetBoolean());
        var newsItems = home.GetProperty("news").EnumerateArray().ToArray();
        Assert.Equal(2, newsItems.Length);
        Assert.Equal("Mais recente", newsItems[0].GetProperty("title").GetString());
        Assert.Equal("Anterior", newsItems[1].GetProperty("title").GetString());
        Assert.DoesNotContain("occupancy", homeRaw, StringComparison.OrdinalIgnoreCase);

        // 2. Privacy notice works when paused + published
        using var privacyResp = await client.GetAsync($"/api/public/booking/{Slug}/privacy");
        Assert.Equal(HttpStatusCode.OK, privacyResp.StatusCode);
        Assert.True(privacyResp.Headers.CacheControl!.NoStore);
        Assert.Equal(
            "Aviso de privacidade",
            (await privacyResp.Content.ReadFromJsonAsync<PublicBookingPrivacy>())!.PrivacyNotice
        );

        // 3. Team photo works when paused + published
        using var photoResp = await client.GetAsync($"/api/public/booking/{Slug}/images/{practitionerId}");
        Assert.Equal(HttpStatusCode.OK, photoResp.StatusCode);
        Assert.Equal("image/png", photoResp.Content.Headers.ContentType!.MediaType);

        // 4. Booking page, slots and anonymous POST request are rejected (404) when paused
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.GetAsync($"/api/public/booking/{Slug}")).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (
                await client.GetAsync(
                    $"/api/public/booking/{Slug}/slots?serviceId={serviceId}&date=2026-11-25"
                )
            ).StatusCode
        );
        var csrf = await client.GetFromJsonAsync<CsrfTokenView>("/api/auth/csrf");
        using var anonPost = new HttpRequestMessage(HttpMethod.Post, $"/api/public/booking/{Slug}/requests")
        {
            Content = JsonContent.Create(
                new OnlineBookingRequest(
                    serviceId,
                    practitionerId,
                    "2026-11-25T10:00:00Z",
                    "Maria Teste",
                    "912345678",
                    null,
                    true
                )
            ),
        };
        anonPost.Headers.Add("X-CSRF-TOKEN", csrf!.Token);
        anonPost.Headers.Add("Idempotency-Key", "paused-anon-1");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(anonPost)).StatusCode);

        // 5. Portal sign-in and historical requests work when paused + published, while portal POST request is 404
        using var redeemReq = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/patient-portal/session/{Slug}/redeem"
        )
        {
            Content = JsonContent.Create(new { token = new string('a', 43) }),
        };
        redeemReq.Headers.Add("X-CSRF-TOKEN", csrf.Token);
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(redeemReq)).StatusCode);

        // Public home stays impersonal even with a portal session cookie attached
        using var homeWithCookie = await client.GetAsync($"/api/public/booking/{Slug}/home");
        Assert.Equal(HttpStatusCode.OK, homeWithCookie.StatusCode);
        var homeWithCookieRaw = await homeWithCookie.Content.ReadAsStringAsync();
        Assert.DoesNotContain("portal-user", homeWithCookieRaw, StringComparison.OrdinalIgnoreCase);

        // Historical portal requests remain accessible with no-store
        using var portalHistory = await client.GetAsync(
            $"/api/patient-portal/session/{Slug}/requests?page=1"
        );
        Assert.Equal(HttpStatusCode.OK, portalHistory.StatusCode);
        Assert.True(portalHistory.Headers.CacheControl!.NoStore);
        var history = await portalHistory.Content.ReadFromJsonAsync<JsonElement>();
        var historyItem = Assert.Single(history.GetProperty("items").EnumerateArray());
        Assert.Equal("Accepted", historyItem.GetProperty("status").GetString());

        // Portal POST booking request is rejected (404) when paused
        var portalCsrf = await client.GetFromJsonAsync<CsrfTokenView>($"/api/patient-portal/session/{Slug}");
        using var portalPost = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/patient-portal/session/{Slug}/requests"
        )
        {
            Content = JsonContent.Create(
                new OnlineBookingRequest(
                    serviceId,
                    practitionerId,
                    "2026-11-25T10:00:00Z",
                    "Maria Teste",
                    "912345678",
                    null,
                    true
                )
            ),
        };
        portalPost.Headers.Add("X-CSRF-TOKEN", portalCsrf!.Token);
        portalPost.Headers.Add("Idempotency-Key", "paused-portal-1");
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(portalPost)).StatusCode);
    }

    private static WebApplicationFactory<Program> Staff(
        ControllerTests.ControllerFactory root,
        Mock<IPublicNewsRepository>? news = null,
        string role = "Admin",
        bool licensed = true,
        Mock<IOnlineBookingRepository>? booking = null,
        TimeProvider? clock = null
    )
    {
        return root.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                if (news is not null)
                {
                    services.RemoveAll<IPublicNewsRepository>();
                    services.AddSingleton(news.Object);
                }

                if (booking is not null)
                {
                    services.RemoveAll<IOnlineBookingRepository>();
                    services.AddSingleton(booking.Object);
                }

                if (clock is not null)
                {
                    services.RemoveAll<TimeProvider>();
                    services.AddSingleton(clock);
                }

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

    private static async Task<HttpResponseMessage> Send(
        HttpClient client,
        HttpMethod method,
        string url,
        object body
    )
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        using var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        return await client.SendAsync(request);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow()
        {
            return Now;
        }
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
