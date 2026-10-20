using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Repositories;
using GabineteFlow.Infrastructure.Services;
using GabineteFlow.Scheduling.Abstractions;
using GabineteFlow.Scheduling.Availability;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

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
    public async Task Page_offers_working_hours_and_only_approval_reserves_the_slot()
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
        Assert.Contains(slots[0], await Slots(visitor, s, null));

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

    [PostgresFact]
    public async Task Unverified_parallel_requests_do_not_consume_capacity_and_only_one_can_be_approved()
    {
        var s = await Configure(practitioners: 1);
        using var visitor = Anonymous();
        var slot = (await Slots(visitor, s, null)).Min();
        await visitor.GetAsync("/api/auth/csrf");
        var results = await Task.WhenAll(
            Enumerable.Range(0, 5).Select(i => Request(visitor, s, slot, null, $"91300000{i}"))
        );
        Assert.All(results, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        foreach (var result in results)
            result.Dispose();
        Assert.Contains(slot, await Slots(visitor, s, null));
        var pending = (await s.Staff.GetFromJsonAsync<JsonElement[]>("/api/online-booking/requests"))!
            .Where(r => r.GetProperty("startsAt").GetDateTimeOffset() == slot)
            .ToArray();
        // Configure retires earlier practitioners; identify this scenario's requests by their contact.
        pending = pending
            .Where(r => r.GetProperty("patientPhone").GetString()!.StartsWith("91300000"))
            .ToArray();
        Assert.Equal(5, pending.Length);
        using var accepted = await Send(
            s.Staff,
            HttpMethod.Post,
            $"/api/online-booking/requests/{pending[0].GetProperty("id").GetGuid()}/approve",
            null,
            version: pending[0].GetProperty("version").GetInt32()
        );
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        using var conflict = await Send(
            s.Staff,
            HttpMethod.Post,
            $"/api/online-booking/requests/{pending[1].GetProperty("id").GetGuid()}/approve",
            null,
            version: pending[1].GetProperty("version").GetInt32()
        );
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.DoesNotContain(slot, await Slots(visitor, s, null));
    }

    [PostgresFact]
    public async Task Public_receipt_replays_after_approval_and_rejects_changed_payload_without_creating_patients()
    {
        var s = await Configure(practitioners: 1);
        using var visitor = Anonymous();
        var slot = (await Slots(visitor, s, null)).Min();
        var key = Guid.NewGuid().ToString();
        var body = new OnlineBookingRequest(
            s.Service,
            null,
            slot.ToString("O"),
            "Pessoa Teste",
            "914000001",
            null,
            true,
            null
        );
        using var first = await Send(
            visitor,
            HttpMethod.Post,
            $"/api/public/booking/{s.Slug}/requests",
            body,
            key
        );
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var receipt = await first.Content.ReadAsStringAsync();
        var pending = (await s.Staff.GetFromJsonAsync<JsonElement[]>("/api/online-booking/requests"))!.Single(
            r => r.GetProperty("patientPhone").GetString() == "914000001"
        );
        using var accepted = await Send(
            s.Staff,
            HttpMethod.Post,
            $"/api/online-booking/requests/{pending.GetProperty("id").GetGuid()}/approve",
            null,
            version: pending.GetProperty("version").GetInt32()
        );
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        using var replay = await Send(
            visitor,
            HttpMethod.Post,
            $"/api/public/booking/{s.Slug}/requests",
            body,
            key
        );
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Equal(receipt, await replay.Content.ReadAsStringAsync());
        using var changed = await Send(
            visitor,
            HttpMethod.Post,
            $"/api/public/booking/{s.Slug}/requests",
            body with
            {
                Name = "Outra Pessoa",
            },
            key
        );
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(1, await db.Patients.CountAsync(p => p.Phone == "914000001"));
    }

    [PostgresFact]
    public async Task Expired_requests_cannot_be_approved_and_public_contacts_never_reuse_a_verified_patient()
    {
        var s = await Configure(practitioners: 1);
        using var visitor = Anonymous();
        var slot = (await Slots(visitor, s, null)).Min();
        var phone = "915000001";
        var patientId = await Created(
            await Send(
                s.Staff,
                HttpMethod.Post,
                "/api/patients",
                new { name = "Paciente Online " + phone, phone }
            )
        );
        using var created = await Request(visitor, s, slot, null, phone);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var pending = (await s.Staff.GetFromJsonAsync<JsonElement[]>("/api/online-booking/requests"))!.Single(
            r => r.GetProperty("patientPhone").GetString() == phone
        );
        Assert.NotEqual(patientId, pending.GetProperty("patientId").GetGuid());
        var id = pending.GetProperty("id").GetGuid();
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE \"Appointments\" SET \"OnlineRequestExpiresAt\" = CURRENT_TIMESTAMP - interval '1 minute' WHERE \"Id\" = {id}"
            );
        }
        using var expired = await Send(
            s.Staff,
            HttpMethod.Post,
            $"/api/online-booking/requests/{id}/approve",
            null,
            version: pending.GetProperty("version").GetInt32()
        );
        Assert.Equal(HttpStatusCode.Conflict, expired.StatusCode);
        var expiry = fixture
            .Factory.Services.GetServices<IHostedService>()
            .OfType<OnlineRequestExpiryService>()
            .Single();
        await expiry.RunOnceAsync(default);
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var appointment = await db.Appointments.SingleAsync(x => x.Id == id);
            Assert.False(appointment.PendingApproval);
            Assert.Equal(AppointmentStatus.Cancelled, appointment.Status);
            Assert.True(
                await db.AuditEntries.AnyAsync(x =>
                    x.ResourceId == id && x.Action == "Appointment.OnlineExpired"
                )
            );
        }
        Assert.Contains(slot, await Slots(visitor, s, null));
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
        using var unrestricted = await Send(
            s.Staff,
            HttpMethod.Put,
            $"/api/practitioners/{person}/availability",
            new AvailabilityDefinition(
                false,
                [new WeeklyWindow((int)s.Day.DayOfWeek, 9 * 60, 12 * 60)],
                [],
                latest.GetProperty("version").GetInt32()
            )
        );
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

    [PostgresFact]
    public async Task Team_slot_search_uses_constant_database_queries()
    {
        var s = await Configure(practitioners: 4);
        var counter = new QueryCounter();
        await using var db = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(fixture.Connection)
                .AddInterceptors(counter)
                .Options
        );
        var repository = new SlotRepository(db, new AgendaAccessContext());
        var from = new DateTimeOffset(s.Day.ToDateTime(new TimeOnly(9, 0)), TimeSpan.Zero);
        var one = await repository.SearchManyAsync(
            fixture.ClinicId,
            [s.Practitioners[0]],
            s.Service,
            from,
            from.AddHours(4),
            15,
            default
        );
        var singleCount = counter.Count;
        counter.Count = 0;
        var team = await repository.SearchManyAsync(
            fixture.ClinicId,
            s.Practitioners,
            s.Service,
            from,
            from.AddHours(4),
            15,
            default
        );
        Assert.Equal(6, singleCount);
        Assert.Equal(singleCount, counter.Count);
        Assert.Equal(4, team.Count);
        Assert.Equal(one[s.Practitioners[0]].TimeZone, team[s.Practitioners[0]].TimeZone);
        Assert.Equal(one[s.Practitioners[0]].Items, team[s.Practitioners[0]].Items);
    }

    private sealed class QueryCounter : DbCommandInterceptor
    {
        public int Count { get; set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken ct = default
        )
        {
            Count++;
            return ValueTask.FromResult(result);
        }
    }

    [PostgresFact]
    public async Task Concurrent_retries_create_only_one_public_patient_and_receipt()
    {
        var s = await Configure(practitioners: 1);
        using var visitor = Anonymous();
        var slot = (await Slots(visitor, s, null)).Min();
        var key = Guid.NewGuid().ToString();
        var body = new OnlineBookingRequest(
            s.Service,
            s.Practitioners[0],
            slot.ToString("O"),
            "Pessoa Repetida",
            "916000001",
            null,
            true
        );
        await visitor.GetAsync("/api/auth/csrf");
        var results = await Task.WhenAll(
            Enumerable
                .Range(0, 4)
                .Select(_ =>
                    Send(visitor, HttpMethod.Post, $"/api/public/booking/{s.Slug}/requests", body, key)
                )
        );
        Assert.All(results, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));
        var receipts = await Task.WhenAll(results.Select(response => response.Content.ReadAsStringAsync()));
        Assert.Single(receipts.Distinct());
        foreach (var response in results)
            response.Dispose();
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(1, await db.Patients.CountAsync(x => x.Phone == "916000001"));
        Assert.Equal(1, await db.PublicBookingSubmissions.CountAsync(x => x.Key == key));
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
