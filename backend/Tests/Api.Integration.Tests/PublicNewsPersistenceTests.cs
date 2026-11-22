using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class PublicNewsPersistenceTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly JsonSerializerOptions NewsJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter<PublicNewsStatus>() },
    };

    [PostgresFact]
    public async Task Explicit_publication_with_booking_off_serves_home_and_blocks_booking_while_legacy_inactive_stays_hidden()
    {
        var organizationId = await OrganizationIdAsync();
        var legacyNoProfileSlug = $"legado-sem-perfil-{Guid.NewGuid():N}"[..36];
        var legacyNullFlagSlug = $"legado-nulo-{Guid.NewGuid():N}"[..36];
        var publishedSlug = $"pausa-publicada-{Guid.NewGuid():N}"[..36];

        // Seed two legacy inactive clinics under the same installation company:
        // one without a PublicProfile row and one with PublicProfile.PagePublished == null.
        await using (var seed = OpenContext())
        {
            var legacyNoProfile = new Clinic(Guid.NewGuid(), "Gabinete Legado Sem Perfil");
            var legacyNullFlag = new Clinic(Guid.NewGuid(), "Gabinete Legado Flag Nula");
            var legacyNews = new PublicNews(
                legacyNullFlag.Id,
                "Novidade oculta legado",
                "Não pode aparecer enquanto a página estiver inativa.",
                new DateTimeOffset(2026, 11, 20, 9, 0, 0, TimeSpan.Zero)
            );
            legacyNews.Publish(new DateTimeOffset(2026, 11, 20, 9, 5, 0, TimeSpan.Zero));

            seed.AddRange(
                legacyNoProfile,
                legacyNullFlag,
                new ClinicOrganization(legacyNoProfile.Id, organizationId),
                new ClinicOrganization(legacyNullFlag.Id, organizationId),
                new OnlineBookingSettings(legacyNoProfile.Id, legacyNoProfileSlug),
                new OnlineBookingSettings(legacyNullFlag.Id, legacyNullFlagSlug),
                new PublicProfile(legacyNullFlag.Id),
                legacyNews
            );
            await seed.SaveChangesAsync();
        }

        using var visitor = fixture.Client();
        foreach (var hiddenSlug in new[] { legacyNoProfileSlug, legacyNullFlagSlug })
        {
            Assert.Equal(
                HttpStatusCode.NotFound,
                (await visitor.GetAsync($"/api/public/booking/{hiddenSlug}/home")).StatusCode
            );
            Assert.Equal(
                HttpStatusCode.NotFound,
                (await visitor.GetAsync($"/api/public/booking/{hiddenSlug}/privacy")).StatusCode
            );
            Assert.Equal(
                HttpStatusCode.NotFound,
                (await visitor.GetAsync($"/api/public/booking/{hiddenSlug}")).StatusCode
            );
        }

        using var admin = await LoginAdminAsync(fixture.Client());

        // Configure the primary clinic with booking OFF.
        var settingsVersion = await SettingsVersionAsync(admin);
        using var savedSettings = await OnlineBookingTests.Send(
            admin,
            HttpMethod.Put,
            "/api/online-booking/settings",
            new SaveOnlineBookingSettings(
                Enabled: false,
                Slug: publishedSlug,
                MinNoticeHours: 0,
                MaxDaysAhead: 30,
                ServiceIds: [],
                Intro: "Marcações temporariamente suspensas.",
                Version: settingsVersion,
                PrivacyNotice: "Aviso sintético de privacidade."
            )
        );
        Assert.Equal(HttpStatusCode.OK, savedSettings.StatusCode);

        // Explicitly publish the public page while booking remains disabled.
        var profileVersion = await ProfileVersionAsync(admin);
        using var publishProfile = await OnlineBookingTests.Send(
            admin,
            HttpMethod.Put,
            "/api/online-booking/profile",
            new SavePublicProfile(
                Tagline: "Página publicada em pausa",
                About: "Informação institucional sintética.",
                AddressLine: null,
                PostalCode: null,
                City: "Porto",
                Phone: null,
                Email: null,
                OpeningHours: null,
                Highlights: ["Atendimento presencial"],
                ShowServices: true,
                ShowTeam: true,
                ShowEquipment: false,
                ShowContacts: true,
                Version: profileVersion,
                PagePublished: true
            )
        );
        Assert.Equal(HttpStatusCode.OK, publishProfile.StatusCode);
        var publishedProfile = (await publishProfile.Content.ReadFromJsonAsync<PublicProfileView>())!;
        Assert.True(publishedProfile.PagePublished);
        Assert.Equal(profileVersion + 1, publishedProfile.Version);

        // Saving profile without pagePublished preserves persisted true in PostgreSQL.
        using var preserveProfile = await OnlineBookingTests.Send(
            admin,
            HttpMethod.Put,
            "/api/online-booking/profile",
            new SavePublicProfile(
                Tagline: "Página ainda publicada",
                About: "Informação institucional sintética.",
                AddressLine: null,
                PostalCode: null,
                City: "Porto",
                Phone: null,
                Email: null,
                OpeningHours: null,
                Highlights: ["Atendimento presencial"],
                ShowServices: true,
                ShowTeam: true,
                ShowEquipment: false,
                ShowContacts: true,
                Version: publishedProfile.Version,
                PagePublished: null
            )
        );
        Assert.Equal(HttpStatusCode.OK, preserveProfile.StatusCode);
        var preservedProfile = (await preserveProfile.Content.ReadFromJsonAsync<PublicProfileView>())!;
        Assert.True(preservedProfile.PagePublished);
        Assert.Equal(publishedProfile.Version + 1, preservedProfile.Version);

        await using (var verify = OpenContext())
        {
            var persisted = await verify
                .PublicProfiles.AsNoTracking()
                .SingleAsync(x => x.ClinicId == fixture.ClinicId);
            Assert.True(persisted.PagePublished);
            Assert.Equal(preservedProfile.Version, persisted.Version);
        }

        // Anonymous visitor can read home and privacy, with bookingPaused=true and bookingAvailable=false.
        using var homeResponse = await visitor.GetAsync($"/api/public/booking/{publishedSlug}/home");
        Assert.Equal(HttpStatusCode.OK, homeResponse.StatusCode);
        Assert.True(homeResponse.Headers.CacheControl!.NoStore);
        var home = (await homeResponse.Content.ReadFromJsonAsync<PublicHomePage>())!;
        Assert.Equal(publishedSlug, home.Slug);
        Assert.True(home.BookingPaused);
        Assert.False(home.BookingAvailable);
        Assert.Equal("Página ainda publicada", home.Tagline);
        Assert.Equal("Marcações temporariamente suspensas.", home.Intro);

        using var privacyResponse = await visitor.GetAsync($"/api/public/booking/{publishedSlug}/privacy");
        Assert.Equal(HttpStatusCode.OK, privacyResponse.StatusCode);
        Assert.True(privacyResponse.Headers.CacheControl!.NoStore);
        var privacy = (await privacyResponse.Content.ReadFromJsonAsync<PublicBookingPrivacy>())!;
        Assert.Equal("Aviso sintético de privacidade.", privacy.PrivacyNotice);

        // Booking read/write endpoints stay blocked (404) while booking is disabled.
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await visitor.GetAsync($"/api/public/booking/{publishedSlug}")).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (
                await visitor.GetAsync(
                    $"/api/public/booking/{publishedSlug}/slots?serviceId={Guid.NewGuid()}&date=2026-11-25"
                )
            ).StatusCode
        );
        using var blockedRequest = await OnlineBookingTests.Send(
            visitor,
            HttpMethod.Post,
            $"/api/public/booking/{publishedSlug}/requests",
            new OnlineBookingRequest(
                Guid.NewGuid(),
                null,
                "2026-11-25T10:00:00Z",
                "Utente Sintético",
                "912345678",
                null,
                true
            ),
            key: $"paused-pg-{Guid.NewGuid():N}"
        );
        Assert.Equal(HttpStatusCode.Unauthorized, blockedRequest.StatusCode);

        // Explicitly unpublishing hides both home and privacy again.
        using var unpublishProfile = await OnlineBookingTests.Send(
            admin,
            HttpMethod.Put,
            "/api/online-booking/profile",
            new SavePublicProfile(
                Tagline: "Página ocultada",
                About: null,
                AddressLine: null,
                PostalCode: null,
                City: null,
                Phone: null,
                Email: null,
                OpeningHours: null,
                Highlights: [],
                ShowServices: true,
                ShowTeam: true,
                ShowEquipment: false,
                ShowContacts: true,
                Version: preservedProfile.Version,
                PagePublished: false
            )
        );
        Assert.Equal(HttpStatusCode.OK, unpublishProfile.StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await visitor.GetAsync($"/api/public/booking/{publishedSlug}/home")).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await visitor.GetAsync($"/api/public/booking/{publishedSlug}/privacy")).StatusCode
        );
    }

    [PostgresFact]
    public async Task Published_news_lifecycle_filters_drafts_withdrawn_and_foreign_clinics_with_persisted_versions()
    {
        var organizationId = await OrganizationIdAsync();
        var slug = $"novidades-pg-{Guid.NewGuid():N}"[..36];
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 20, 10, 0, 0, TimeSpan.Zero));

        // Seed a second clinic with a published news item to prove strict clinic isolation in PostgreSQL.
        Guid foreignNewsId;
        await using (var seed = OpenContext())
        {
            var foreignClinic = new Clinic(Guid.NewGuid(), "Outro Gabinete Sintético");
            var foreignNews = new PublicNews(
                foreignClinic.Id,
                "Novidade de outro gabinete",
                "Conteúdo que não pode aparecer no gabinete principal.",
                clock.Now
            );
            foreignNews.Publish(clock.Now.AddMinutes(5));
            foreignNewsId = foreignNews.Id;

            seed.AddRange(
                foreignClinic,
                new ClinicOrganization(foreignClinic.Id, organizationId),
                foreignNews
            );
            await seed.SaveChangesAsync();
        }

        using var factory = fixture.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(clock);
            })
        );
        using var admin = await LoginAdminAsync(
            factory.CreateClient(new() { BaseAddress = new("https://localhost"), AllowAutoRedirect = false })
        );
        using var visitor = factory.CreateClient(
            new() { BaseAddress = new("https://localhost"), AllowAutoRedirect = false }
        );

        // Publish primary clinic page with booking disabled.
        var settingsVersion = await SettingsVersionAsync(admin);
        using var saveSettings = await OnlineBookingTests.Send(
            admin,
            HttpMethod.Put,
            "/api/online-booking/settings",
            new SaveOnlineBookingSettings(
                Enabled: false,
                Slug: slug,
                MinNoticeHours: 0,
                MaxDaysAhead: 30,
                ServiceIds: [],
                Intro: null,
                Version: settingsVersion
            )
        );
        Assert.Equal(HttpStatusCode.OK, saveSettings.StatusCode);

        var profileVersion = await ProfileVersionAsync(admin);
        using var saveProfile = await OnlineBookingTests.Send(
            admin,
            HttpMethod.Put,
            "/api/online-booking/profile",
            new SavePublicProfile(
                Tagline: "Novidades do gabinete",
                About: null,
                AddressLine: null,
                PostalCode: null,
                City: null,
                Phone: null,
                Email: null,
                OpeningHours: null,
                Highlights: [],
                ShowServices: true,
                ShowTeam: true,
                ShowEquipment: false,
                ShowContacts: true,
                Version: profileVersion,
                PagePublished: true
            )
        );
        Assert.Equal(HttpStatusCode.OK, saveProfile.StatusCode);

        // 1. Draft (stays unpublished, version 1)
        var draft = await CreateNewsAsync(admin, "Rascunho interno", "Ainda não pronto para publicar.");
        Assert.Equal(PublicNewsStatus.Draft, draft.Status);
        Assert.Equal(1, draft.Version);
        Assert.Null(draft.PublishedAt);

        // 2. Older published news (create v1 -> edit v2 -> publish v3 at 10:15 UTC)
        var older = await CreateNewsAsync(admin, "Horário de dezembro", "Texto inicial.");
        using var editOlder = await OnlineBookingTests.Send(
            admin,
            HttpMethod.Put,
            $"/api/online-booking/news/{older.Id}",
            new UpdatePublicNews("Horário de dezembro revisto", "Aberto de segunda a sexta.", older.Version)
        );
        Assert.Equal(HttpStatusCode.OK, editOlder.StatusCode);
        older = (await editOlder.Content.ReadFromJsonAsync<PublicNewsView>(NewsJson))!;
        Assert.Equal(2, older.Version);

        clock.Now = new DateTimeOffset(2026, 11, 20, 10, 15, 0, TimeSpan.Zero);
        using var publishOlder = await OnlineBookingTests.Send(
            admin,
            HttpMethod.Post,
            $"/api/online-booking/news/{older.Id}/publish",
            new ChangePublicNewsStatus(older.Version)
        );
        Assert.Equal(HttpStatusCode.OK, publishOlder.StatusCode);
        older = (await publishOlder.Content.ReadFromJsonAsync<PublicNewsView>(NewsJson))!;
        Assert.Equal(PublicNewsStatus.Published, older.Status);
        Assert.Equal(3, older.Version);
        Assert.Equal(clock.Now, older.PublishedAt);

        // Stale version on persisted row returns 412.
        using var staleWithdraw = await OnlineBookingTests.Send(
            admin,
            HttpMethod.Post,
            $"/api/online-booking/news/{older.Id}/withdraw",
            new ChangePublicNewsStatus(Version: 2)
        );
        Assert.Equal(HttpStatusCode.PreconditionFailed, staleWithdraw.StatusCode);

        // 3. Retired news (create v1 -> publish v2 at 11:00 UTC -> withdraw v3)
        clock.Now = new DateTimeOffset(2026, 11, 20, 10, 45, 0, TimeSpan.Zero);
        var retired = await CreateNewsAsync(admin, "Aviso temporário", "Será retirado.");
        clock.Now = new DateTimeOffset(2026, 11, 20, 11, 0, 0, TimeSpan.Zero);
        using var publishRetired = await OnlineBookingTests.Send(
            admin,
            HttpMethod.Post,
            $"/api/online-booking/news/{retired.Id}/publish",
            new ChangePublicNewsStatus(retired.Version)
        );
        Assert.Equal(HttpStatusCode.OK, publishRetired.StatusCode);
        retired = (await publishRetired.Content.ReadFromJsonAsync<PublicNewsView>(NewsJson))!;
        Assert.Equal(2, retired.Version);

        clock.Now = new DateTimeOffset(2026, 11, 20, 11, 30, 0, TimeSpan.Zero);
        using var withdrawRetired = await OnlineBookingTests.Send(
            admin,
            HttpMethod.Post,
            $"/api/online-booking/news/{retired.Id}/withdraw",
            new ChangePublicNewsStatus(retired.Version)
        );
        Assert.Equal(HttpStatusCode.OK, withdrawRetired.StatusCode);
        retired = (await withdrawRetired.Content.ReadFromJsonAsync<PublicNewsView>(NewsJson))!;
        Assert.Equal(PublicNewsStatus.Withdrawn, retired.Status);
        Assert.Equal(3, retired.Version);

        // 4. Newer published news (create v1 -> publish v2 at 12:00 UTC)
        clock.Now = new DateTimeOffset(2026, 11, 20, 11, 45, 0, TimeSpan.Zero);
        var newer = await CreateNewsAsync(admin, "Nova especialidade", "Já disponível para consulta.");
        clock.Now = new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);
        using var publishNewer = await OnlineBookingTests.Send(
            admin,
            HttpMethod.Post,
            $"/api/online-booking/news/{newer.Id}/publish",
            new ChangePublicNewsStatus(newer.Version)
        );
        Assert.Equal(HttpStatusCode.OK, publishNewer.StatusCode);
        newer = (await publishNewer.Content.ReadFromJsonAsync<PublicNewsView>(NewsJson))!;
        Assert.Equal(PublicNewsStatus.Published, newer.Status);
        Assert.Equal(2, newer.Version);
        Assert.Equal(clock.Now, newer.PublishedAt);

        // Cross-clinic mutations return 404.
        using var foreignEdit = await OnlineBookingTests.Send(
            admin,
            HttpMethod.Put,
            $"/api/online-booking/news/{foreignNewsId}",
            new UpdatePublicNews("Alteração indevida", "Bloqueado", 2)
        );
        Assert.Equal(HttpStatusCode.NotFound, foreignEdit.StatusCode);
        using var foreignWithdraw = await OnlineBookingTests.Send(
            admin,
            HttpMethod.Post,
            $"/api/online-booking/news/{foreignNewsId}/withdraw",
            new ChangePublicNewsStatus(2)
        );
        Assert.Equal(HttpStatusCode.NotFound, foreignWithdraw.StatusCode);

        // Admin listing contains all 4 items of this clinic with persisted versions, and excludes foreign clinic.
        var adminList = (
            await admin.GetFromJsonAsync<PublicNewsView[]>("/api/online-booking/news", NewsJson)
        )!;
        Assert.DoesNotContain(adminList, x => x.Id == foreignNewsId);
        Assert.Equal(1, Assert.Single(adminList, x => x.Id == draft.Id).Version);
        Assert.Equal(3, Assert.Single(adminList, x => x.Id == older.Id).Version);
        Assert.Equal(3, Assert.Single(adminList, x => x.Id == retired.Id).Version);
        Assert.Equal(2, Assert.Single(adminList, x => x.Id == newer.Id).Version);

        // Public home returns ONLY published news of this clinic ordered newest-first.
        using var homeResponse = await visitor.GetAsync($"/api/public/booking/{slug}/home");
        Assert.Equal(HttpStatusCode.OK, homeResponse.StatusCode);
        Assert.True(homeResponse.Headers.CacheControl!.NoStore);
        var home = (await homeResponse.Content.ReadFromJsonAsync<PublicHomePage>())!;
        Assert.NotNull(home.News);
        Assert.Equal([newer.Id, older.Id], home.News.Select(x => x.Id).ToArray());
        Assert.Equal(
            ["Nova especialidade", "Horário de dezembro revisto"],
            home.News.Select(x => x.Title).ToArray()
        );
        Assert.Equal(
            [newer.PublishedAt!.Value, older.PublishedAt!.Value],
            home.News.Select(x => x.PublishedAt).ToArray()
        );

        // Verify PostgreSQL persisted rows and technical-only audit entries.
        await using var verify = OpenContext();
        var persisted = await verify
            .PublicNews.AsNoTracking()
            .Where(x => x.ClinicId == fixture.ClinicId)
            .ToDictionaryAsync(x => x.Id);
        Assert.Equal((PublicNewsStatus.Draft, 1), (persisted[draft.Id].Status, persisted[draft.Id].Version));
        Assert.Equal(
            (PublicNewsStatus.Published, 3),
            (persisted[older.Id].Status, persisted[older.Id].Version)
        );
        Assert.Equal(
            (PublicNewsStatus.Withdrawn, 3),
            (persisted[retired.Id].Status, persisted[retired.Id].Version)
        );
        Assert.Equal(
            (PublicNewsStatus.Published, 2),
            (persisted[newer.Id].Status, persisted[newer.Id].Version)
        );

        var newsIds = new[] { draft.Id, older.Id, retired.Id, newer.Id };
        var auditActions = await verify
            .AuditEntries.AsNoTracking()
            .Where(x => x.ClinicId == fixture.ClinicId && newsIds.Contains(x.ResourceId))
            .Select(x => x.Action)
            .ToListAsync();
        Assert.Contains("OnlineBooking.NewsCreated", auditActions);
        Assert.Contains("OnlineBooking.NewsUpdated", auditActions);
        Assert.Contains("OnlineBooking.NewsPublished", auditActions);
        Assert.Contains("OnlineBooking.NewsWithdrawn", auditActions);
        Assert.All(
            auditActions,
            action => Assert.StartsWith("OnlineBooking.News", action, StringComparison.Ordinal)
        );
    }

    private async Task<Guid> OrganizationIdAsync()
    {
        await using var db = OpenContext();
        return await db
            .ClinicOrganizations.AsNoTracking()
            .Where(x => x.ClinicId == fixture.ClinicId)
            .Select(x => x.OrganizationId)
            .SingleAsync();
    }

    private async Task<HttpClient> LoginAdminAsync(HttpClient client)
    {
        using var login = await OnlineBookingTests.Send(
            client,
            HttpMethod.Post,
            "/api/auth/login",
            new { username = "admin", password = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        return client;
    }

    private static async Task<int> SettingsVersionAsync(HttpClient admin)
    {
        using var response = await admin.GetAsync("/api/online-booking/settings");
        if (response.StatusCode == HttpStatusCode.NoContent)
            return 0;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<OnlineBookingSettingsView>())!.Version;
    }

    private static async Task<int> ProfileVersionAsync(HttpClient admin)
    {
        var profile = (await admin.GetFromJsonAsync<PublicProfileView>("/api/online-booking/profile"))!;
        return profile.Version;
    }

    private static async Task<PublicNewsView> CreateNewsAsync(HttpClient admin, string title, string body)
    {
        using var response = await OnlineBookingTests.Send(
            admin,
            HttpMethod.Post,
            "/api/online-booking/news",
            new CreatePublicNews(title, body)
        );
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
        return (await response.Content.ReadFromJsonAsync<PublicNewsView>(NewsJson))!;
    }

    private ApplicationDbContext OpenContext() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(fixture.Connection).Options);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
