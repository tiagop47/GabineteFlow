using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Repositories;
using GabineteFlow.Infrastructure.Services;
using GabineteFlow.Scheduling.Abstractions;
using GabineteFlow.Scheduling.Availability;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace GabineteFlow.Api.Integration.Tests;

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
    public async Task Portal_reads_only_its_own_submissions_and_retains_them_after_approval()
    {
        var s = await Configure(practitioners: 1);
        using var staff = s.Staff;
        using var visitor = Anonymous();
        var slots = await Slots(visitor, s, null);

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var booking = scope.ServiceProvider.GetRequiredService<PublicBookingApplicationService>();
        var target = await booking.ResolveAsync(s.Slug, default);
        const string owner = "portal-account-a";
        const string other = "portal-account-b";
        var request = new OnlineBookingRequest(
            s.Service,
            s.Practitioners[0],
            slots[0].ToString("O"),
            "Pessoa de teste",
            "918000081",
            "partilhado@example.invalid",
            true
        );
        var key = Guid.NewGuid().ToString("N");
        var receipt = await booking.RequestAsync(target, request, key, owner, default);
        Assert.Equal(receipt, await booking.RequestAsync(target, request, key, owner, default));
        await Assert.ThrowsAsync<ConflictException>(() =>
            booking.RequestAsync(target, request, key, other, default)
        );
        await booking.RequestAsync(
            target,
            request with
            {
                StartsAt = slots[1].ToString("O"),
                Phone = "918000082",
            },
            Guid.NewGuid().ToString("N"),
            other,
            default
        );
        await booking.RequestAsync(
            s.Slug,
            request with
            {
                StartsAt = slots[2].ToString("O"),
                Phone = "918000083",
            },
            Guid.NewGuid().ToString("N"),
            default
        );

        var first = Assert.Single((await booking.ListPortalRequestsAsync(target, owner, 1, default)).Items);
        Assert.Equal(PortalBookingStatus.Pending, first.Status);
        Assert.Equal(slots[0], first.StartsAt);
        var second = Assert.Single((await booking.ListPortalRequestsAsync(target, other, 1, default)).Items);
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(slots[1], second.StartsAt);
        Assert.Empty((await booking.ListPortalRequestsAsync(target, owner, 2, default)).Items);
        var queued = Assert.Single(await PendingFrom(s, "918000081"));
        using var approval = await Send(
            staff,
            HttpMethod.Post,
            $"/api/online-booking/requests/{first.Id}/approve",
            null,
            version: queued.GetProperty("version").GetInt32()
        );
        Assert.Equal(HttpStatusCode.OK, approval.StatusCode);
        var accepted = Assert.Single(
            (await booking.ListPortalRequestsAsync(target, owner, 1, default)).Items
        );
        Assert.Equal(first with { Status = PortalBookingStatus.Accepted }, accepted);
    }

    [PostgresFact]
    public async Task Equivalent_phone_formats_share_one_pending_limit_under_concurrency()
    {
        var s = await Configure(practitioners: 1);
        using var visitor = Anonymous();
        var slot = (await Slots(visitor, s, null))[0];
        using var initial = await Request(visitor, s, slot, null, "918000071");
        Assert.Equal(HttpStatusCode.Created, initial.StatusCode);
        var attempts = await Task.WhenAll(
            Request(visitor, s, slot, null, "+351918000071"),
            Request(visitor, s, slot, null, "918 000 071")
        );
        try
        {
            Assert.Single(attempts, x => x.StatusCode == HttpStatusCode.Created);
            Assert.Single(attempts, x => x.StatusCode == HttpStatusCode.Conflict);
        }
        finally
        {
            foreach (var attempt in attempts)
                attempt.Dispose();
        }
        Assert.Equal(2, (await PendingFrom(s, "918000071", "+351918000071")).Length);
    }

    [PostgresFact]
    public async Task Foreign_contacts_with_the_same_suffix_do_not_share_a_limit_or_duplicate_suggestion()
    {
        var s = await Configure(practitioners: 1);
        using var visitor = Anonymous();
        await NewPatient(s.Staff, "Contacto estrangeiro fictício", "+33918000072");
        var slot = (await Slots(visitor, s, null))[0];
        using var first = await Request(visitor, s, slot, null, "+33918000072");
        using var second = await Request(visitor, s, slot, null, "+33918000072");
        using var domestic = await Request(visitor, s, slot, null, "918000072");
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Equal(HttpStatusCode.Created, domestic.StatusCode);
        var pending = Assert.Single(await PendingFrom(s, "918000072"));
        Assert.Empty(pending.GetProperty("possibleDuplicates").EnumerateArray());
    }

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
        var request = Assert.Single(await PendingFrom(s, "912000001"));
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
        Assert.Empty(await PendingFrom(s, "912000001"));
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
        Assert.Empty(await PendingFrom(s, "912000002", "912000003"));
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
        var expiry = fixture.Factory.Services.GetRequiredService<OnlineRequestExpiryService>();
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
            people[i] = await FixtureStaffProvisioning.PractitionerAsync(fixture, $"Online {i} {marker}");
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

    [PostgresFact]
    public async Task The_reception_chooses_the_existing_record_and_nothing_merges_by_itself()
    {
        var s = await Configure(practitioners: 1);
        using var visitor = Anonymous();
        var existing = await NewPatient(s.Staff, "Cliente Habitual", "+351917000001");
        var slot = (await Slots(visitor, s, null))[0];

        using (var created = await Request(visitor, s, slot, null, "917000001"))
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var request = Assert.Single(await PendingFrom(s, "917000001"));
        var unverified = request.GetProperty("patientId").GetGuid();
        Assert.NotEqual(existing, unverified);
        var suggestion = Assert.Single(request.GetProperty("possibleDuplicates").EnumerateArray());
        Assert.Equal(existing, suggestion.GetProperty("id").GetGuid());

        var url = $"/api/online-booking/requests/{request.GetProperty("id").GetGuid()}/approve";
        var version = request.GetProperty("version").GetInt32();
        using (
            var unknown = await Send(
                s.Staff,
                HttpMethod.Post,
                url,
                new { existingPatientId = Guid.NewGuid() },
                version: version
            )
        )
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Single(await PendingFrom(s, "917000001"));

        using var accepted = await Send(
            s.Staff,
            HttpMethod.Post,
            url,
            new { existingPatientId = existing },
            version: version
        );
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        Assert.Equal(
            existing,
            (await accepted.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("patientId").GetGuid()
        );

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.False((await db.Patients.SingleAsync(x => x.Id == unverified)).Active);
        Assert.True((await db.Patients.SingleAsync(x => x.Id == existing)).Active);
        Assert.True(
            await db.AuditEntries.AnyAsync(x =>
                x.ResourceId == unverified && x.Action == "Patient.OnlineDuplicateRetired"
            )
        );
    }

    [PostgresFact]
    public async Task Choosing_a_record_that_is_busy_at_that_time_is_refused_and_keeps_the_request()
    {
        var s = await Configure(practitioners: 2);
        using var visitor = Anonymous();
        var existing = await NewPatient(s.Staff, "Cliente Ocupado", "+351917000002");
        var slot = (await Slots(visitor, s, null))[0];
        using (var first = await Request(visitor, s, slot, s.Practitioners[0], "917000002"))
            Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var firstRequest = Assert.Single(await PendingFrom(s, "917000002"));
        using (
            var taken = await Send(
                s.Staff,
                HttpMethod.Post,
                $"/api/online-booking/requests/{firstRequest.GetProperty("id").GetGuid()}/approve",
                new { existingPatientId = existing },
                version: firstRequest.GetProperty("version").GetInt32()
            )
        )
            Assert.Equal(HttpStatusCode.OK, taken.StatusCode);

        using (var second = await Request(visitor, s, slot, s.Practitioners[1], "917000002"))
            Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        var secondRequest = Assert.Single(await PendingFrom(s, "917000002"));
        using var refused = await Send(
            s.Staff,
            HttpMethod.Post,
            $"/api/online-booking/requests/{secondRequest.GetProperty("id").GetGuid()}/approve",
            new { existingPatientId = existing },
            version: secondRequest.GetProperty("version").GetInt32()
        );

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Single(await PendingFrom(s, "917000002"));
    }

    private static async Task<Guid> NewPatient(HttpClient staff, string name, string phone)
    {
        using var created = await Send(staff, HttpMethod.Post, "/api/patients", new { name, phone });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private HttpClient Anonymous() => fixture.Client();

    // The fixture is shared and test order is not fixed: other scenarios may leave requests pending.
    private static async Task<JsonElement[]> PendingFrom(Setup s, params string[] phones)
    {
        var pending = await s.Staff.GetFromJsonAsync<JsonElement[]>("/api/online-booking/requests");
        return pending!.Where(r => phones.Contains(r.GetProperty("patientPhone").GetString())).ToArray();
    }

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
