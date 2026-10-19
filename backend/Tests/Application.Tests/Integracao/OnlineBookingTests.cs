using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Infrastructure;
using GabineteFlow.Scheduling.Availability;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Application.Tests.Integracao;

// Public booking page (module OnlineBooking; licensed implicitly in single-clinic mode).
public sealed class OnlineBookingTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private sealed record Setup(
        HttpClient Staff,
        string Slug,
        Guid Service,
        Guid[] Practitioners,
        DateOnly Day
    );

    [PostgresFact]
    public async Task Page_offers_only_working_hours_and_a_request_holds_the_slot_until_the_reception_accepts()
    {
        var s = await Configure(practitioners: 1);
        using var visitor = Anonymous();
        var page = await visitor.GetFromJsonAsync<JsonElement>($"/api/public/booking/{s.Slug}");
        Assert.Single(page.GetProperty("services").EnumerateArray());
        Assert.False(page.TryGetProperty("price", out _));

        var slots = await Slots(visitor, s, null);
        Assert.NotEmpty(slots);
        // Working hours 09:00–12:00 Lisbon with a 30-minute service: first 09:00, last 11:30.
        Assert.All(
            slots,
            slot =>
            {
                var local = TimeZoneInfo.ConvertTime(
                    slot,
                    TimeZoneInfo.FindSystemTimeZoneById("Europe/Lisbon")
                );
                Assert.InRange(local.TimeOfDay, TimeSpan.FromHours(9), TimeSpan.FromHours(11.5));
            }
        );

        using var created = await Request(visitor, s, slots[0], null, "912000001");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var pending = await s.Staff.GetFromJsonAsync<JsonElement[]>("/api/online-booking/requests");
        var request = Assert.Single(pending!);
        Assert.Equal("912000001", request.GetProperty("patientPhone").GetString());
        Assert.DoesNotContain(slots[0], await Slots(visitor, s, null));

        using var accepted = await Send(
            s.Staff,
            HttpMethod.Post,
            $"/api/online-booking/requests/{request.GetProperty("id").GetGuid()}/approve",
            null,
            version: request.GetProperty("version").GetInt32()
        );
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        Assert.False(
            (await accepted.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("pendingApproval")
                .GetBoolean()
        );
        Assert.Empty((await s.Staff.GetFromJsonAsync<JsonElement[]>("/api/online-booking/requests"))!);
    }

    [PostgresFact]
    public async Task Bots_missing_consent_and_unknown_or_disabled_pages_are_refused_without_writing()
    {
        var s = await Configure(practitioners: 1);
        using var visitor = Anonymous();
        var slot = (await Slots(visitor, s, null))[0];
        using var bot = await Request(visitor, s, slot, null, "912000002", website: "http://spam");
        Assert.Equal(HttpStatusCode.BadRequest, bot.StatusCode);
        using var noConsent = await Request(visitor, s, slot, null, "912000003", consent: false);
        Assert.Equal(HttpStatusCode.BadRequest, noConsent.StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await visitor.GetAsync("/api/public/booking/nao-existe")).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await visitor.GetAsync("/api/public/booking/X%20Y")).StatusCode
        );

        using var disabled = await Send(
            s.Staff,
            HttpMethod.Put,
            "/api/online-booking/settings",
            new SaveOnlineBookingSettings(
                false,
                s.Slug,
                0,
                180,
                [s.Service],
                null,
                await SettingsVersion(s.Staff)
            )
        );
        Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await visitor.GetAsync($"/api/public/booking/{s.Slug}")).StatusCode
        );
        Assert.Empty((await s.Staff.GetFromJsonAsync<JsonElement[]>("/api/online-booking/requests"))!);
    }

    // "Any practitioner": simultaneous visitors choosing the same time must be spread over the free
    // practitioners instead of all colliding on the first one.
    [PostgresFact]
    public async Task Simultaneous_requests_for_any_practitioner_fill_every_free_practitioner_and_never_double_book()
    {
        var s = await Configure(practitioners: 4);
        using var visitor = Anonymous();
        var slot = (await Slots(visitor, s, null)).Min();
        // Like a browser that loaded the page: the antiforgery cookie exists before the simultaneous submits.
        await visitor.GetAsync("/api/auth/csrf");
        var results = await Task.WhenAll(
            Enumerable.Range(0, 5).Select(i => Request(visitor, s, slot, null, $"91300000{i}"))
        );
        var summary = string.Join(
            " | ",
            await Task.WhenAll(
                results.Select(async r => $"{(int)r.StatusCode} {await r.Content.ReadAsStringAsync()}")
            )
        );
        Assert.True(results.Count(r => r.StatusCode == HttpStatusCode.Created) == 4, summary);
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Conflict);

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var booked = await db
            .Appointments.Where(x => x.StartsAt == slot && x.PendingApproval)
            .Select(x => x.PractitionerId)
            .ToListAsync();
        Assert.Equal(4, booked.Distinct().Count());
    }

    [PostgresFact]
    public async Task Summer_time_local_day_is_searched_in_UTC_and_preserves_local_working_hours()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Lisbon");
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var summer = Enumerable
            .Range(1, 179)
            .Select(today.AddDays)
            .First(day => zone.GetUtcOffset(day.ToDateTime(new TimeOnly(12, 0))) != TimeSpan.Zero);
        var s = await Configure(practitioners: 1, specificDay: summer);
        using var visitor = Anonymous();
        var starts = await Slots(visitor, s, s.Practitioners[0]);
        Assert.NotEmpty(starts);
        Assert.All(starts, start => Assert.Equal(TimeSpan.Zero, start.Offset));
        Assert.Equal(
            new TimeOnly(9, 0),
            TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(starts[0], zone).DateTime)
        );
        Assert.All(
            starts,
            start =>
                Assert.Equal(summer, DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(start, zone).DateTime))
        );
    }

    [PostgresFact]
    public async Task Empty_team_availability_is_diagnosed_and_cannot_be_published_until_hours_are_configured()
    {
        var s = await Configure(practitioners: 1);
        var person = s.Practitioners[0];
        var availability = await s.Staff.GetFromJsonAsync<JsonElement>(
            $"/api/practitioners/{person}/availability"
        );
        using var closed = await Send(
            s.Staff,
            HttpMethod.Put,
            $"/api/practitioners/{person}/availability",
            new AvailabilityDefinition(true, [], [], availability.GetProperty("version").GetInt32())
        );
        Assert.Equal(HttpStatusCode.OK, closed.StatusCode);
        using var visitor = Anonymous();
        var page = await visitor.GetFromJsonAsync<JsonElement>($"/api/public/booking/{s.Slug}");
        Assert.Empty(page.GetProperty("practitioners").EnumerateArray());
        var readiness = await s.Staff.GetFromJsonAsync<JsonElement>("/api/online-booking/readiness");
        Assert.Empty(readiness.GetProperty("bookablePractitioners").EnumerateArray());
        Assert.Equal(
            person,
            Assert
                .Single(readiness.GetProperty("unavailablePractitioners").EnumerateArray())
                .GetProperty("id")
                .GetGuid()
        );
        using var rejected = await Send(
            s.Staff,
            HttpMethod.Put,
            "/api/online-booking/settings",
            new SaveOnlineBookingSettings(
                true,
                s.Slug,
                0,
                180,
                [s.Service],
                null,
                await SettingsVersion(s.Staff)
            )
        );
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        // The leader supplies real hours; readiness and the public page immediately use the same source.
        var latest = await s.Staff.GetFromJsonAsync<JsonElement>($"/api/practitioners/{person}/availability");
        using var unrestricted = await Send(s.Staff, HttpMethod.Put, $"/api/practitioners/{person}/availability",
            new AvailabilityDefinition(false, [new WeeklyWindow((int)s.Day.DayOfWeek, 9 * 60, 12 * 60)], [], latest.GetProperty("version").GetInt32()));
        Assert.Equal(HttpStatusCode.OK, unrestricted.StatusCode);
        page = await visitor.GetFromJsonAsync<JsonElement>($"/api/public/booking/{s.Slug}");
        Assert.Empty(page.GetProperty("practitioners").EnumerateArray());
        latest = await s.Staff.GetFromJsonAsync<JsonElement>($"/api/practitioners/{person}/availability");
        using var opened = await Send(
            s.Staff,
            HttpMethod.Put,
            $"/api/practitioners/{person}/availability",
            new AvailabilityDefinition(
                true,
                [new WeeklyWindow((int)s.Day.DayOfWeek, 9 * 60, 12 * 60)],
                [],
                latest.GetProperty("version").GetInt32()
            )
        );
        Assert.Equal(HttpStatusCode.OK, opened.StatusCode);
        Assert.NotEmpty(await Slots(visitor, s, person));
        readiness = await s.Staff.GetFromJsonAsync<JsonElement>("/api/online-booking/readiness");
        Assert.Single(readiness.GetProperty("bookablePractitioners").EnumerateArray());
        Assert.Empty(readiness.GetProperty("unavailablePractitioners").EnumerateArray());
        using var anonymousReadiness = await visitor.GetAsync("/api/online-booking/readiness");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousReadiness.StatusCode);
    }

    private async Task<Setup> Configure(int practitioners, DateOnly? specificDay = null)
    {
        var staff = fixture.Client();
        Assert.Equal(
            HttpStatusCode.NoContent,
            (
                await Send(
                    staff,
                    HttpMethod.Post,
                    "/api/auth/login",
                    new { username = "admin", password = fixture.Password }
                )
            ).StatusCode
        );
        // Scenarios share the fixture clinic: retire earlier scenarios' practitioners so "any practitioner" is deterministic.
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            foreach (
                var old in await db
                    .Practitioners.Where(x => x.ClinicId == fixture.ClinicId && x.Active)
                    .ToListAsync()
            )
                old.Deactivate();
            await db.SaveChangesAsync();
        }
        var marker = Guid.NewGuid().ToString("N")[..8];
        var service = await Created(
            await Send(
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
        // A Monday at least a week ahead, inside the 180-day window.
        var day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7);
        while (day.DayOfWeek != DayOfWeek.Monday)
            day = day.AddDays(1);
        day = specificDay ?? day;
        var people = new Guid[practitioners];
        for (var i = 0; i < practitioners; i++)
        {
            people[i] = await Created(
                await Send(
                    staff,
                    HttpMethod.Post,
                    "/api/practitioners",
                    new { name = $"Online {i} {marker}" }
                )
            );
            using var hours = await Send(
                staff,
                HttpMethod.Put,
                $"/api/practitioners/{people[i]}/availability",
                new AvailabilityDefinition(
                    true,
                    [new WeeklyWindow((int)day.DayOfWeek, 9 * 60, 12 * 60)],
                    [],
                    0
                )
            );
            Assert.Equal(HttpStatusCode.OK, hours.StatusCode);
        }
        var slug = "teste-" + marker;
        using var saved = await Send(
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
                await SettingsVersion(staff)
            )
        );
        Assert.True(saved.StatusCode == HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        return new(staff, slug, service, people, day);
    }

    private static async Task<int> SettingsVersion(HttpClient staff)
    {
        using var response = await staff.GetAsync("/api/online-booking/settings");
        return response.StatusCode == HttpStatusCode.NoContent
            ? 0
            : (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetInt32();
    }

    private HttpClient Anonymous() => fixture.Client();

    private static async Task<List<DateTimeOffset>> Slots(HttpClient visitor, Setup s, Guid? practitioner)
    {
        var query =
            $"/api/public/booking/{s.Slug}/slots?serviceId={s.Service}&date={s.Day:yyyy-MM-dd}"
            + (practitioner is null ? "" : $"&practitionerId={practitioner}");
        var items = await visitor.GetFromJsonAsync<JsonElement[]>(query);
        return items!
            .Where(x => s.Practitioners.Contains(x.GetProperty("practitionerId").GetGuid()))
            .Select(x => x.GetProperty("startsAt").GetDateTimeOffset())
            .Distinct()
            .Order()
            .ToList();
    }

    private static Task<HttpResponseMessage> Request(
        HttpClient visitor,
        Setup s,
        DateTimeOffset start,
        Guid? practitioner,
        string phone,
        string? website = null,
        bool consent = true
    ) =>
        Send(
            visitor,
            HttpMethod.Post,
            $"/api/public/booking/{s.Slug}/requests",
            new OnlineBookingRequest(
                s.Service,
                practitioner,
                start.ToString("O"),
                "Paciente Online " + phone,
                phone,
                null,
                consent,
                website
            ),
            key: Guid.NewGuid().ToString()
        );

    private static async Task<HttpResponseMessage> Send(
        HttpClient client,
        HttpMethod method,
        string url,
        object? body,
        string? key = null,
        int? version = null
    )
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        var request = new HttpRequestMessage(method, url)
        {
            Content = body is null ? null : JsonContent.Create(body),
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        if (key is not null)
            request.Headers.Add("Idempotency-Key", key);
        if (version is not null)
            request.Headers.Add("If-Match", $"\"{version}\"");
        return await client.SendAsync(request);
    }

    private static async Task<Guid> Created(HttpResponseMessage response)
    {
        Assert.True(
            response.StatusCode == HttpStatusCode.Created,
            await response.Content.ReadAsStringAsync()
        );
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }
}
