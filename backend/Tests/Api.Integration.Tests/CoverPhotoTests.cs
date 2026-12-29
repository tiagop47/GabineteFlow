using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using GabineteFlow.Scheduling.Availability;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;

namespace GabineteFlow.Api.Integration.Tests;

/// <summary>HTTP coverage of the homepage cover image: admin management with optimistic versions,
/// the anonymous public read tied to the homepage publication rule, and the home/metadata exposure.</summary>
public sealed class CoverPhotoTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string CoverUrl = "/api/online-booking/cover-photo";

    [PostgresFact]
    public async Task Admin_reads_writes_and_removes_the_cover_with_version_checks()
    {
        var staff = await StaffClientAsync();
        await EnsureNoCoverAsync(staff);

        using var empty = await staff.GetAsync(CoverUrl);
        Assert.Equal(HttpStatusCode.OK, empty.StatusCode);
        Assert.True(empty.Headers.CacheControl!.NoStore);
        var view = await empty.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Null, view.GetProperty("pngBase64").ValueKind);
        // Other scenarios share this fixture clinic and may leave a versioned row behind.
        var baseline = Version(view);

        foreach (var invalid in new[] { "not-base64!!", "", Png(64, 64), Png(50, 28) })
        {
            using var rejected = await OnlineBookingTests.Send(
                staff,
                HttpMethod.Put,
                CoverUrl,
                new SaveOnlineBookingCoverPhoto(invalid, baseline)
            );
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        }

        using var oversized = await OnlineBookingTests.Send(
            staff,
            HttpMethod.Put,
            CoverUrl,
            new SaveOnlineBookingCoverPhoto(Png(272, 153, true), baseline)
        );
        Assert.Equal(HttpStatusCode.BadRequest, oversized.StatusCode);

        var image = Png(320, 180);
        using var saved = await OnlineBookingTests.Send(
            staff,
            HttpMethod.Put,
            CoverUrl,
            new SaveOnlineBookingCoverPhoto(image, baseline)
        );
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.True(saved.Headers.CacheControl!.NoStore);
        var stored = await saved.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(baseline + 1, Version(stored));
        Assert.False(string.IsNullOrEmpty(stored.GetProperty("pngBase64").GetString()));

        using var current = await staff.GetAsync(CoverUrl);
        var read = await current.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(baseline + 1, Version(read));
        Assert.StartsWith("iVBORw0KGgo", read.GetProperty("pngBase64").GetString(), StringComparison.Ordinal);

        using var stalePut = await OnlineBookingTests.Send(
            staff,
            HttpMethod.Put,
            CoverUrl,
            new SaveOnlineBookingCoverPhoto(Png(640, 360), baseline)
        );
        Assert.Equal(HttpStatusCode.PreconditionFailed, stalePut.StatusCode);

        using var missingIfMatch = await OnlineBookingTests.Send(staff, HttpMethod.Delete, CoverUrl, null);
        Assert.Equal(HttpStatusCode.PreconditionFailed, missingIfMatch.StatusCode);
        using var badIfMatch = await DeleteWithIfMatchAsync(staff, "\"abc\"");
        Assert.Equal(HttpStatusCode.PreconditionFailed, badIfMatch.StatusCode);
        // Malformed entity-tags (unmatched quotes) must not clear the image.
        foreach (var malformed in new[] { $"\"{baseline + 1}", $"{baseline + 1}\"", $"W/\"{baseline + 1}" })
        {
            using var rejected = await DeleteWithIfMatchAsync(staff, malformed);
            Assert.Equal(HttpStatusCode.PreconditionFailed, rejected.StatusCode);
        }

        using var staleDelete = await OnlineBookingTests.Send(
            staff,
            HttpMethod.Delete,
            CoverUrl,
            null,
            version: baseline
        );
        Assert.Equal(HttpStatusCode.PreconditionFailed, staleDelete.StatusCode);

        using var deleted = await OnlineBookingTests.Send(
            staff,
            HttpMethod.Delete,
            CoverUrl,
            null,
            version: baseline + 1
        );
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        Assert.True(deleted.Headers.CacheControl!.NoStore);
        var cleared = await deleted.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("pngBase64").ValueKind);
        Assert.Equal(baseline + 2, Version(cleared));

        // Removing an already empty cover is idempotent and does not bump the version again.
        using var again = await OnlineBookingTests.Send(
            staff,
            HttpMethod.Delete,
            CoverUrl,
            null,
            version: baseline + 2
        );
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(baseline + 2, Version(await again.Content.ReadFromJsonAsync<JsonElement>()));

        // A weak entity-tag with the current version is accepted.
        using var weak = await DeleteWithIfMatchAsync(staff, $"W/\"{baseline + 2}\"");
        Assert.Equal(HttpStatusCode.OK, weak.StatusCode);
    }

    [PostgresFact]
    public async Task Cover_endpoints_require_admin_and_the_online_booking_module()
    {
        var anonymous = fixture.Client();
        using var noSession = await anonymous.GetAsync(CoverUrl);
        Assert.Equal(HttpStatusCode.Unauthorized, noSession.StatusCode);

        var reception = await LoginAsync("reception");
        foreach (var request in CoverRequests(reception))
        {
            using var response = await request();
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        var practitionerName = "capa-" + Guid.NewGuid().ToString("N")[..8];
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Setup:Username"] = practitionerName,
                    ["Setup:Password"] = fixture.Password,
                    ["Setup:Role"] = "Practitioner",
                }
            )
            .Build();
        await GabineteFlow.Api.Setup.BootstrapAsync(fixture.Factory.Services, config, fixture.ClinicId);
        var practitioner = await LoginAsync(practitionerName);
        foreach (var request in CoverRequests(practitioner))
        {
            using var response = await request();
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    [PostgresFact]
    public async Task Public_cover_follows_the_homepage_publication_rule()
    {
        var s = await ConfigureAsync();
        using var staff = s.Staff;
        using var visitor = fixture.Client();
        var coverPath = $"/api/public/booking/{s.Slug}/cover";

        // Hidden homepage (PagePublished=false wins over Enabled=true): no cover, no home.
        await SetPagePublishedAsync(staff, false);
        await PutCoverAsync(staff, Png(320, 180));
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync(coverPath)).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await visitor.GetAsync($"/api/public/booking/{s.Slug}/home")).StatusCode
        );

        // Explicit publication wins over paused booking: cover and home stay reachable.
        await SetPagePublishedAsync(staff, true);
        using var published = await visitor.GetAsync(coverPath);
        Assert.Equal(HttpStatusCode.OK, published.StatusCode);
        Assert.Equal("image/png", published.Content.Headers.ContentType!.MediaType);
        Assert.True(published.Headers.CacheControl!.NoStore);
        Assert.Equal("nosniff", published.Headers.GetValues("X-Content-Type-Options").Single());
        var bytes = await published.Content.ReadAsByteArrayAsync();
        Assert.Equal(new byte[] { 137, 80, 78, 71 }, bytes[..4]);

        await SetBookingEnabledAsync(staff, s, false);
        Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync(coverPath)).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await visitor.GetAsync($"/api/public/booking/{s.Slug}")).StatusCode
        );

        // Hiding the page again hides the cover even though the image row still exists.
        await SetPagePublishedAsync(staff, false);
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync(coverPath)).StatusCode);
        await SetPagePublishedAsync(staff, true);
        await SetBookingEnabledAsync(staff, s, true);

        using var deleted = await OnlineBookingTests.Send(
            staff,
            HttpMethod.Delete,
            CoverUrl,
            null,
            version: await CoverVersionAsync(staff)
        );
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync(coverPath)).StatusCode);
    }

    [PostgresFact]
    public async Task Home_and_page_metadata_expose_the_cover_only_when_present()
    {
        var s = await ConfigureAsync();
        using var staff = s.Staff;
        await EnsureNoCoverAsync(staff);
        var coverUrl = $"/api/public/booking/{s.Slug}/cover";

        using var before = fixture.Client();
        var home = await before.GetFromJsonAsync<JsonElement>($"/api/public/booking/{s.Slug}/home");
        Assert.Equal(JsonValueKind.Null, home.GetProperty("coverImageUrl").ValueKind);
        var html = await before.GetStringAsync($"/g/{s.Slug}");
        Assert.DoesNotContain("og:image", html);
        Assert.DoesNotContain("summary_large_image", html);

        await PutCoverAsync(staff, Png(640, 360));

        // A fresh host gets a fresh metadata cache, so the new cover is rendered immediately.
        using var after = fixture.Client();
        home = await after.GetFromJsonAsync<JsonElement>($"/api/public/booking/{s.Slug}/home");
        Assert.Equal(coverUrl, home.GetProperty("coverImageUrl").GetString());
        html = await after.GetStringAsync($"/g/{s.Slug}");
        Assert.Contains($"<meta property=\"og:image\" content=\"https://localhost{coverUrl}\" />", html);
        Assert.Contains($"<meta name=\"twitter:image\" content=\"https://localhost{coverUrl}\" />", html);
        Assert.Contains("summary_large_image", html);

        // The booking page never uses the homepage cover.
        var bookingHtml = await after.GetStringAsync($"/marcar/{s.Slug}");
        Assert.DoesNotContain(coverUrl, bookingHtml);
        Assert.DoesNotContain("og:image", bookingHtml);

        await DeleteCoverAsync(staff);
        using var removed = fixture.Client();
        home = await removed.GetFromJsonAsync<JsonElement>($"/api/public/booking/{s.Slug}/home");
        Assert.Equal(JsonValueKind.Null, home.GetProperty("coverImageUrl").ValueKind);
        html = await removed.GetStringAsync($"/g/{s.Slug}");
        Assert.DoesNotContain("og:image", html);
    }

    [PostgresFact]
    public async Task Cover_images_stay_inside_their_own_clinic()
    {
        var s = await ConfigureAsync();
        using var staff = s.Staff;
        await EnsureNoCoverAsync(staff);
        var otherSlug = "outro-" + Guid.NewGuid().ToString("N")[..8];

        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var otherClinic = new Clinic(Guid.NewGuid(), "Outro gabinete");
            db.AddRange(otherClinic, new ClinicOrganization(otherClinic.Id, otherClinic.Id));
            var settings = new OnlineBookingSettings(otherClinic.Id, otherSlug);
            settings.Update(true, otherSlug, 0, 30, [Guid.NewGuid()], null);
            db.OnlineBookingSettings.Add(settings);
            await db.SaveChangesAsync();
        }

        using var visitor = fixture.Client();
        var otherCover = $"/api/public/booking/{otherSlug}/cover";
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync(otherCover)).StatusCode);

        await PutCoverAsync(staff, Png(320, 180));
        Assert.Equal(
            HttpStatusCode.OK,
            (await visitor.GetAsync($"/api/public/booking/{s.Slug}/cover")).StatusCode
        );
        // The other clinic has its own address and no cover: this clinic's image never leaks.
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync(otherCover)).StatusCode);
        await DeleteCoverAsync(staff);
    }

    [Fact]
    public async Task Cover_endpoints_stay_closed_without_the_online_booking_module()
    {
        using var root = new ControllerTests.ControllerFactory();
        var photos = new Mock<IOnlineBookingPhotoRepository>(MockBehavior.Strict);
        var slug = "sem-modulo";
        var booking = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        booking
            .Setup(x => x.FindPublicPageBySlugAsync(slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PublicBookingTarget(root.ClinicId, root.ClinicId));
        var modules = new Mock<IOrganizationModules>();
        modules
            .Setup(x =>
                x.HasModuleAsync(root.ClinicId, OnlineBookingModule.Code, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(false);
        // Admin role with Core only: OnlineBooking is not licensed for this organization.
        var rights = new Mock<IEstablishmentAccessService>();
        rights
            .Setup(x => x.ResolveContextAsync("actor", It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new EstablishmentAccessResult(
                    EstablishmentAccessStatus.Authorized,
                    new EstablishmentExecutionContext(
                        root.ClinicId,
                        root.ClinicId,
                        "actor",
                        "Admin",
                        new HashSet<string> { "Core" }
                    )
                )
            );
        using var factory = root.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IOnlineBookingPhotoRepository>();
                services.AddSingleton(photos.Object);
                services.RemoveAll<IOnlineBookingRepository>();
                services.AddSingleton(booking.Object);
                services.RemoveAll<IOrganizationModules>();
                services.AddSingleton(modules.Object);
                services.RemoveAll<IEstablishmentAccessService>();
                services.AddSingleton(rights.Object);
            })
        );
        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        client.DefaultRequestHeaders.Add("X-Test-Role", "Admin");

        foreach (var request in CoverRequests(client))
        {
            using var response = await request();
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        photos.VerifyNoOtherCalls();

        // The public address answers like any unlicensed organization: indistinguishable 404.
        using var cover = await client.GetAsync($"/api/public/booking/{slug}/cover");
        Assert.Equal(HttpStatusCode.NotFound, cover.StatusCode);
    }

    [PostgresFact]
    public async Task Admin_cannot_reach_another_clinic_cover_through_establishment_selection()
    {
        var s = await ConfigureAsync();
        using var staff = s.Staff;
        var otherSlug = "outro-" + Guid.NewGuid().ToString("N")[..8];
        var otherPng = Convert.FromBase64String(Png(320, 180));
        Guid otherClinic;
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var other = new Clinic(Guid.NewGuid(), "Outro gabinete");
            otherClinic = other.Id;
            db.AddRange(other, new ClinicOrganization(other.Id, other.Id));
            var settings = new OnlineBookingSettings(other.Id, otherSlug);
            settings.Update(true, otherSlug, 0, 30, [Guid.NewGuid()], null);
            db.OnlineBookingSettings.Add(settings);
            var cover = new OnlineBookingCoverPhoto(other.Id);
            cover.SetPng(otherPng);
            db.OnlineBookingCoverPhotos.Add(cover);
            await db.SaveChangesAsync();
        }

        using var visitor = fixture.Client();
        var otherCover = $"/api/public/booking/{otherSlug}/cover";
        using (var published = await visitor.GetAsync(otherCover))
        {
            Assert.Equal(HttpStatusCode.OK, published.StatusCode);
            Assert.Equal(otherPng, await published.Content.ReadAsByteArrayAsync());
        }

        // Selecting the other establishment is refused before any cover read or write.
        foreach (var request in CoverRequests(staff, otherClinic))
        {
            using var response = await request();
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        // The other clinic's cover is untouched and this clinic's own flow still works.
        using (var still = await visitor.GetAsync(otherCover))
        {
            Assert.Equal(HttpStatusCode.OK, still.StatusCode);
            Assert.Equal(otherPng, await still.Content.ReadAsByteArrayAsync());
        }

        await PutCoverAsync(staff, Png(320, 180));
        Assert.Equal(
            HttpStatusCode.OK,
            (await visitor.GetAsync($"/api/public/booking/{s.Slug}/cover")).StatusCode
        );
        await DeleteCoverAsync(staff);
    }

    [PostgresFact]
    public async Task Concurrent_cover_saves_with_the_same_version_leave_exactly_one_winner()
    {
        var staff = await StaffClientAsync();
        await EnsureNoCoverAsync(staff);
        var version = await CoverVersionAsync(staff);

        var first = OnlineBookingTests.Send(
            staff,
            HttpMethod.Put,
            CoverUrl,
            new SaveOnlineBookingCoverPhoto(Png(320, 180), version)
        );
        var second = OnlineBookingTests.Send(
            staff,
            HttpMethod.Put,
            CoverUrl,
            new SaveOnlineBookingCoverPhoto(Png(336, 189), version)
        );
        var responses = await Task.WhenAll(first, second);
        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.PreconditionFailed));
        foreach (var response in responses)
        {
            response.Dispose();
        }

        await DeleteCoverAsync(staff);
    }

    [PostgresFact]
    public async Task Cover_image_lookup_revalidates_slug_and_publication_in_one_query()
    {
        var s = await ConfigureAsync();
        using var staff = s.Staff;
        await PutCoverAsync(staff, Png(320, 180));

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IOnlineBookingRepository>();
        var ct = CancellationToken.None;
        Assert.NotNull(await repository.GetCoverImageAsync(fixture.ClinicId, s.Slug, ct));
        // A wrong slug or another clinic never resolves this clinic's image.
        Assert.Null(await repository.GetCoverImageAsync(fixture.ClinicId, s.Slug + "-outro", ct));
        Assert.Null(await repository.GetCoverImageAsync(Guid.NewGuid(), s.Slug, ct));

        // Unpublishing the page hides the image even though the row still exists.
        await SetPagePublishedAsync(staff, false);
        Assert.Null(await repository.GetCoverImageAsync(fixture.ClinicId, s.Slug, ct));
        await SetPagePublishedAsync(staff, true);
        Assert.NotNull(await repository.GetCoverImageAsync(fixture.ClinicId, s.Slug, ct));

        await DeleteCoverAsync(staff);
    }

    [PostgresFact]
    public async Task Cover_wins_over_a_published_practitioner_photo_in_page_metadata()
    {
        var s = await ConfigureAsync();
        using var staff = s.Staff;
        await EnsureNoCoverAsync(staff);
        var practitionerImage = $"/api/public/booking/{s.Slug}/images/{s.Practitioner}";

        // With only a published practitioner photo, it is the link-preview fallback.
        using var photo = await OnlineBookingTests.Send(
            staff,
            HttpMethod.Put,
            $"/api/online-booking/practitioners/{s.Practitioner}/photo",
            new SaveOnlineBookingPhoto(Png(64, 64), true, false, 0)
        );
        Assert.Equal(HttpStatusCode.OK, photo.StatusCode);
        var photoVersion = (await photo.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("version")
            .GetInt32();
        using var before = fixture.Client();
        var html = await before.GetStringAsync($"/g/{s.Slug}");
        Assert.Contains(
            $"<meta property=\"og:image\" content=\"https://localhost{practitionerImage}\" />",
            html
        );

        // Once the cover exists it takes precedence over the practitioner photo.
        await PutCoverAsync(staff, Png(640, 360));
        using var after = fixture.Client();
        html = await after.GetStringAsync($"/g/{s.Slug}");
        var coverUrl = $"/api/public/booking/{s.Slug}/cover";
        Assert.Contains($"<meta property=\"og:image\" content=\"https://localhost{coverUrl}\" />", html);
        Assert.Contains($"<meta name=\"twitter:image\" content=\"https://localhost{coverUrl}\" />", html);
        Assert.DoesNotContain(practitionerImage, html);

        await DeleteCoverAsync(staff);
        // Do not leave a published practitioner photo behind: it would become the og:image
        // fallback of other scenarios sharing this fixture clinic.
        using var unpublished = await OnlineBookingTests.Send(
            staff,
            HttpMethod.Put,
            $"/api/online-booking/practitioners/{s.Practitioner}/photo",
            new SaveOnlineBookingPhoto(null, false, false, photoVersion)
        );
        Assert.Equal(HttpStatusCode.OK, unpublished.StatusCode);
    }

    private sealed record Setup(HttpClient Staff, string Slug, Guid Service, Guid Practitioner);

    private async Task<Setup> ConfigureAsync()
    {
        var staff = await StaffClientAsync();
        var marker = Guid.NewGuid().ToString("N")[..8];
        var service = await Created(
            await OnlineBookingTests.Send(
                staff,
                HttpMethod.Post,
                "/api/services",
                new
                {
                    name = $"Avaliação {marker}",
                    durationMinutes = 30,
                    price = 25,
                }
            )
        );
        var practitioner = await FixtureStaffProvisioning.PractitionerAsync(fixture, $"Online {marker}");
        var day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7);
        while (day.DayOfWeek != DayOfWeek.Monday)
        {
            day = day.AddDays(1);
        }

        using var hours = await OnlineBookingTests.Send(
            staff,
            HttpMethod.Put,
            $"/api/practitioners/{practitioner}/availability",
            new AvailabilityDefinition(true, [new WeeklyWindow((int)day.DayOfWeek, 9 * 60, 12 * 60)], [], 0)
        );
        Assert.Equal(HttpStatusCode.OK, hours.StatusCode);
        var slug = "capa-" + marker;
        using var saved = await OnlineBookingTests.Send(
            staff,
            HttpMethod.Put,
            "/api/online-booking/settings",
            new SaveOnlineBookingSettings(
                true,
                slug,
                0,
                180,
                [service],
                "Bem-vindo",
                await SettingsVersionAsync(staff)
            )
        );
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        // Scenarios share the fixture clinic: leave the homepage explicitly published so visibility
        // does not depend on the profile left behind by an earlier test.
        await SetPagePublishedAsync(staff, true);
        return new Setup(staff, slug, service, practitioner);
    }

    private async Task<HttpClient> StaffClientAsync()
    {
        var staff = fixture.Client();
        Assert.Equal(
            HttpStatusCode.NoContent,
            (
                await OnlineBookingTests.Send(
                    staff,
                    HttpMethod.Post,
                    "/api/auth/login",
                    new { username = "admin", password = fixture.Password }
                )
            ).StatusCode
        );
        return staff;
    }

    private async Task<HttpClient> LoginAsync(string username)
    {
        var client = fixture.Client();
        Assert.Equal(
            HttpStatusCode.NoContent,
            (
                await OnlineBookingTests.Send(
                    client,
                    HttpMethod.Post,
                    "/api/auth/login",
                    new { username, password = fixture.Password }
                )
            ).StatusCode
        );
        return client;
    }

    private static async Task<int> SettingsVersionAsync(HttpClient staff)
    {
        using var response = await staff.GetAsync("/api/online-booking/settings");
        return response.StatusCode == HttpStatusCode.NoContent
            ? 0
            : (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetInt32();
    }

    private static async Task<int> ProfileVersionAsync(HttpClient staff)
    {
        using var response = await staff.GetAsync("/api/online-booking/profile");
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetInt32();
    }

    private static async Task<int> CoverVersionAsync(HttpClient staff)
    {
        using var response = await staff.GetAsync(CoverUrl);
        return Version(await response.Content.ReadFromJsonAsync<JsonElement>());
    }

    private static int Version(JsonElement view)
    {
        return view.GetProperty("version").GetInt32();
    }

    private static SavePublicProfile Profile(int version, bool? pagePublished)
    {
        return new SavePublicProfile(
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
            version,
            pagePublished
        );
    }

    private static async Task SetPagePublishedAsync(HttpClient staff, bool published)
    {
        using var response = await OnlineBookingTests.Send(
            staff,
            HttpMethod.Put,
            "/api/online-booking/profile",
            Profile(await ProfileVersionAsync(staff), published)
        );
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task SetBookingEnabledAsync(HttpClient staff, Setup s, bool enabled)
    {
        using var response = await OnlineBookingTests.Send(
            staff,
            HttpMethod.Put,
            "/api/online-booking/settings",
            new SaveOnlineBookingSettings(
                enabled,
                s.Slug,
                0,
                180,
                [s.Service],
                "Bem-vindo",
                await SettingsVersionAsync(staff)
            )
        );
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task PutCoverAsync(HttpClient staff, string pngBase64)
    {
        using var response = await OnlineBookingTests.Send(
            staff,
            HttpMethod.Put,
            CoverUrl,
            new SaveOnlineBookingCoverPhoto(pngBase64, await CoverVersionAsync(staff))
        );
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task DeleteCoverAsync(HttpClient staff)
    {
        using var response = await OnlineBookingTests.Send(
            staff,
            HttpMethod.Delete,
            CoverUrl,
            null,
            version: await CoverVersionAsync(staff)
        );
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task EnsureNoCoverAsync(HttpClient staff)
    {
        using var response = await staff.GetAsync(CoverUrl);
        var view = await response.Content.ReadFromJsonAsync<JsonElement>();
        if (view.GetProperty("pngBase64").ValueKind != JsonValueKind.Null)
        {
            await DeleteCoverAsync(staff);
        }
    }

    private static async Task<Guid> Created(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<HttpResponseMessage> DeleteWithIfMatchAsync(HttpClient staff, string ifMatch)
    {
        var csrf = await staff.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        var request = new HttpRequestMessage(HttpMethod.Delete, CoverUrl);
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        // Malformed entity-tags are not valid header values: bypass the typed parser on purpose.
        request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        return await staff.SendAsync(request);
    }

    private static IEnumerable<Func<Task<HttpResponseMessage>>> CoverRequests(
        HttpClient client,
        Guid? establishmentId = null
    )
    {
        yield return () => CoverRequestAsync(client, HttpMethod.Get, null, establishmentId);
        yield return () =>
            CoverRequestAsync(
                client,
                HttpMethod.Put,
                new SaveOnlineBookingCoverPhoto("eA==", 0),
                establishmentId
            );
        yield return () => CoverRequestAsync(client, HttpMethod.Delete, null, establishmentId);
    }

    private static async Task<HttpResponseMessage> CoverRequestAsync(
        HttpClient client,
        HttpMethod method,
        object? body,
        Guid? establishmentId = null
    )
    {
        var request = new HttpRequestMessage(method, CoverUrl)
        {
            Content = body is null ? null : JsonContent.Create(body),
        };
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        if (establishmentId is { } id)
        {
            request.Headers.Add("X-Establishment-Id", id.ToString());
        }

        return await client.SendAsync(request);
    }

    /// <summary>Minimal valid PNG writer (same contract as the unit-test fixture): signature, IHDR,
    /// one IDAT of zlib-compressed scanlines and IEND, with correct CRCs.</summary>
    private static string Png(uint width, uint height, bool noise = false)
    {
        var ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr, width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4), height);
        ihdr[8] = 8;
        ihdr[9] = 6;
        var stride = checked((int)width * 4 + 1);
        var pixels = new byte[stride * (int)height];
        if (noise)
        {
            Random.Shared.NextBytes(pixels);
            for (var row = 0; row < height; row++)
            {
                pixels[row * stride] = 0;
            }
        }

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.SmallestSize, true))
        {
            zlib.Write(pixels);
        }

        using var output = new MemoryStream();
        output.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        Chunk(output, "IHDR", ihdr);
        Chunk(output, "IDAT", compressed.ToArray());
        Chunk(output, "IEND", []);
        return Convert.ToBase64String(output.ToArray());
    }

    private static void Chunk(Stream output, string type, byte[] bytes)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, bytes.Length);
        output.Write(number);
        var payload = System.Text.Encoding.ASCII.GetBytes(type).Concat(bytes).ToArray();
        output.Write(payload);
        var checksum = 0xffffffff;
        foreach (var value in payload)
        {
            checksum ^= value;
            for (var i = 0; i < 8; i++)
            {
                checksum = (checksum & 1) != 0 ? 0xedb88320 ^ (checksum >> 1) : checksum >> 1;
            }
        }

        BinaryPrimitives.WriteUInt32BigEndian(number, ~checksum);
        output.Write(number);
    }
}
