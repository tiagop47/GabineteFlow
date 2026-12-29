using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using GabineteFlow.Application.Abstractions;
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
public sealed partial class OnlineBookingTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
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
        var s = await Configure(1);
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
            target,
            request with
            {
                StartsAt = slots[2].ToString("O"),
                Phone = "918000083",
            },
            Guid.NewGuid().ToString("N"),
            null,
            default
        );

        var first = Assert.Single((await booking.ListPortalRequestsAsync(target, owner, 1, default)).Items);
        Assert.Equal(PortalBookingStatus.Pending, first.Status);
        Assert.Equal(slots[0], first.StartsAt);
        var second = Assert.Single((await booking.ListPortalRequestsAsync(target, other, 1, default)).Items);
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(slots[1], second.StartsAt);
        Assert.Empty((await booking.ListPortalRequestsAsync(target, owner, 2, default)).Items);
        Assert.Equal(
            new PortalOwnContact("Pessoa de teste", "918000081"),
            await booking.GetPortalOwnContactAsync(target, owner, default)
        );
        Assert.Null(await booking.GetPortalOwnContactAsync(target, "unknown-owner", default));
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
        Assert.Null(await booking.GetPortalOwnContactAsync(target, owner, default));
    }

    [PostgresFact]
    public async Task Equivalent_phone_formats_share_one_pending_limit_under_concurrency()
    {
        var s = await Configure(1);
        using var visitor = await AuthenticatePortalVisitorAsync(Anonymous(), s.Slug, PortalEmail());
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
            {
                attempt.Dispose();
            }
        }

        Assert.Equal(2, (await PendingFrom(s, "918000071", "+351918000071")).Length);
    }

    [PostgresFact]
    public async Task Foreign_contacts_with_the_same_suffix_do_not_share_a_limit_or_duplicate_suggestion()
    {
        var s = await Configure(1);
        using var visitor = await AuthenticatePortalVisitorAsync(Anonymous(), s.Slug, PortalEmail());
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
        var s = await Configure(1);
        using var visitor = await AuthenticatePortalVisitorAsync(Anonymous(), s.Slug, PortalEmail());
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
        var s = await Configure(1);
        using var visitor = await AuthenticatePortalVisitorAsync(Anonymous(), s.Slug, PortalEmail());
        var slot = (await Slots(visitor, s, null))[0];
        using var bot = await Request(visitor, s, slot, null, "912000002", "http://spam");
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
        var s = await Configure(1);
        using var visitor = await AuthenticatePortalVisitorAsync(Anonymous(), s.Slug, PortalEmail());
        using var otherVisitor = await AuthenticatePortalVisitorAsync(Anonymous(), s.Slug, PortalEmail());
        var slot = (await Slots(visitor, s, null)).Min();
        await visitor.GetAsync("/api/auth/csrf");
        var results = await Task.WhenAll(
            Enumerable
                .Range(0, 5)
                .Select(i => Request(i < 3 ? visitor : otherVisitor, s, slot, null, $"91300000{i}"))
        );
        Assert.All(results, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        foreach (var result in results)
        {
            result.Dispose();
        }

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
        var s = await Configure(1);
        using var visitor = await AuthenticatePortalVisitorAsync(Anonymous(), s.Slug, PortalEmail());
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
    public async Task Online_approval_cannot_book_an_archived_patient()
    {
        var s = await Configure(1);
        using var staff = s.Staff;
        using var visitor = await AuthenticatePortalVisitorAsync(Anonymous(), s.Slug, PortalEmail());
        var start = (await Slots(visitor, s, null))[0];
        const string phone = "918000089";
        using var created = await Send(
            staff,
            HttpMethod.Post,
            "/api/patients",
            new CreatePatient("Paciente de teste", Phone: phone)
        );
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var patient = Assert.IsType<PatientView>(await created.Content.ReadFromJsonAsync<PatientView>());
        using var archive = await Send(
            staff,
            HttpMethod.Put,
            $"/api/patients/{patient.Id}/active",
            new ChangeActive(false, patient.Version)
        );
        Assert.Equal(HttpStatusCode.OK, archive.StatusCode);
        var archived = Assert.IsType<PatientView>(await archive.Content.ReadFromJsonAsync<PatientView>());

        // A shared, unverified contact never links the request to an existing patient.
        using var request = await Request(visitor, s, start, null, phone);
        Assert.Equal(HttpStatusCode.Created, request.StatusCode);
        var pending = Assert.Single(await PendingFrom(s, phone));
        Assert.NotEqual(patient.Id, pending.GetProperty("patientId").GetGuid());
        var approve = $"/api/online-booking/requests/{pending.GetProperty("id").GetGuid()}/approve";
        var version = pending.GetProperty("version").GetInt32();
        using var blocked = await Send(
            staff,
            HttpMethod.Post,
            approve,
            new ApproveOnlineRequest(patient.Id),
            version: version
        );
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Single(await PendingFrom(s, phone));

        using var restore = await Send(
            staff,
            HttpMethod.Put,
            $"/api/patients/{patient.Id}/active",
            new ChangeActive(true, archived.Version)
        );
        Assert.Equal(HttpStatusCode.OK, restore.StatusCode);
        using var accepted = await Send(
            staff,
            HttpMethod.Post,
            approve,
            new ApproveOnlineRequest(patient.Id),
            version: version
        );
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        Assert.Equal(
            patient.Id,
            (await accepted.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("patientId").GetGuid()
        );
    }

    [PostgresFact]
    public async Task Expired_requests_cannot_be_approved_and_public_contacts_never_reuse_a_verified_patient()
    {
        var s = await Configure(1);
        using var visitor = await AuthenticatePortalVisitorAsync(Anonymous(), s.Slug, PortalEmail());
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
        var s = await Configure(1, summer);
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
        var s = await Configure(1);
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
        var s = await Configure(4);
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

    [PostgresFact]
    public async Task First_slots_match_individual_searches_with_constant_queries_per_board()
    {
        var setup = await Configure(4);
        using var client = setup.Staff;
        var counter = new QueryCounter();
        await using var db = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(fixture.Connection)
                .AddInterceptors(counter)
                .Options
        );
        var access = new AgendaAccessContext();
        var repository = new SlotRepository(db, access);
        var clinic = fixture.ClinicId;
        var from = new DateTimeOffset(setup.Day.ToDateTime(new TimeOnly(9, 0)), TimeSpan.Zero);
        var to = from.AddHours(4);
        var team = setup.Practitioners.OrderDescending().ToArray();
        var services = new List<Guid>();
        var expected = new Dictionary<Guid, AvailableSlot>();
        for (var i = 0; i < 16; i++)
        {
            var machine = new Domain.Entities.Equipment(
                clinic,
                $"Quadro {i}",
                inMaintenance: i == 7,
                cleanupMinutes: i % 3 * 5
            );
            var service = new Domain.Entities.Service(
                clinic,
                $"Sessão {i}",
                20 + i % 3 * 5,
                25,
                equipmentId: machine.Id,
                occupiesPractitioner: i % 2 == 0
            );
            db.AddRange(machine, service);
            services.Add(service.Id);
        }

        await db.SaveChangesAsync();
        foreach (var service in services)
        {
            var individual = await repository.SearchManyAsync(clinic, team, service, from, to, 5, default);
            var first = individual
                .Values.SelectMany(x => x.Items)
                .OrderBy(x => x.StartsAt)
                .ThenBy(x => x.PractitionerId)
                .FirstOrDefault();
            if (first is not null)
            {
                expected.Add(service, first);
            }
        }

        Assert.Equal(15, expected.Count);
        Assert.DoesNotContain(services[7], expected.Keys);
        Assert.All(expected.Values, slot => Assert.Equal(team.Min(), slot.PractitionerId));
        foreach (var count in new[] { 1, 2, 8, 16 })
        {
            counter.Count = 0;
            var subset = services.Take(count).ToArray();
            var actual = await repository.FirstByServiceAsync(clinic, team, subset, from, to, 5, default);
            Assert.Equal(6, counter.Count);
            Assert.Equal(
                expected.Where(x => subset.Contains(x.Key)).OrderBy(x => x.Key),
                actual.OrderBy(x => x.Key)
            );
        }

        access.OwnAgendaOnly = true;
        access.PractitionerId = team[0];
        await Assert.ThrowsAsync<NotFoundException>(() =>
            repository.FirstByServiceAsync(clinic, team, services, from, to, 5, default)
        );
    }

    [PostgresFact]
    public async Task Online_booking_never_offers_or_accepts_a_slot_crossing_clinic_midnight()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Lisbon");
        var day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7);
        while (day.DayOfWeek != DayOfWeek.Monday)
            day = day.AddDays(1);
        var s = await Configure(practitioners: 1, specificDay: day);
        var person = s.Practitioners[0];
        var nextDay = day.AddDays(1);
        var availability = await s.Staff.GetFromJsonAsync<JsonElement>(
            $"/api/practitioners/{person}/availability"
        );
        using var hours = await Send(
            s.Staff,
            HttpMethod.Put,
            $"/api/practitioners/{person}/availability",
            new AvailabilityDefinition(
                true,
                [
                    new WeeklyWindow((int)day.DayOfWeek, 22 * 60, 24 * 60),
                    new WeeklyWindow((int)nextDay.DayOfWeek, 0, 2 * 60),
                ],
                [],
                availability.GetProperty("version").GetInt32()
            )
        );
        Assert.Equal(HttpStatusCode.OK, hours.StatusCode);

        // Clinic-local midnight ending `day`, in UTC; 23:30/23:45/00:00 local sit on either side.
        var dayEndUtc = GabineteFlow.Domain.Rules.LocalDayStartUtc(nextDay, zone);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var repository = new SlotRepository(db, new AgendaAccessContext());
        var team = new[] { person };
        var services = new[] { s.Service };

        // 23:30–00:00 ends exactly at clinic midnight: still offered.
        var atMidnight = await repository.FirstByServiceAsync(
            fixture.ClinicId,
            team,
            services,
            dayEndUtc.AddMinutes(-30),
            dayEndUtc.AddHours(2),
            15,
            default,
            withinSingleClinicDay: true
        );
        var endingAtMidnight = Assert.Single(atMidnight).Value;
        Assert.Equal(dayEndUtc.AddMinutes(-30), endingAtMidnight.StartsAt);
        Assert.Equal(dayEndUtc, endingAtMidnight.EndsAt);

        // 23:45–00:15 crosses clinic midnight: skipped, the next offer is 00:00–00:30.
        var crossed = await repository.FirstByServiceAsync(
            fixture.ClinicId,
            team,
            services,
            dayEndUtc.AddMinutes(-15),
            dayEndUtc.AddHours(2),
            15,
            default,
            withinSingleClinicDay: true
        );
        var nextDaySlot = Assert.Single(crossed).Value;
        Assert.Equal(dayEndUtc, nextDaySlot.StartsAt);
        Assert.Equal(dayEndUtc.AddMinutes(30), nextDaySlot.EndsAt);

        // Internal board searches keep the previous behaviour and still allow the crossing slot.
        var internalSearch = await repository.FirstByServiceAsync(
            fixture.ClinicId,
            team,
            services,
            dayEndUtc.AddMinutes(-15),
            dayEndUtc.AddHours(2),
            15,
            default
        );
        var crossing = Assert.Single(internalSearch).Value;
        Assert.Equal(dayEndUtc.AddMinutes(-15), crossing.StartsAt);
        Assert.Equal(dayEndUtc.AddMinutes(15), crossing.EndsAt);

        var booking = scope.ServiceProvider.GetRequiredService<PublicBookingApplicationService>();
        var target = await booking.ResolveAsync(s.Slug, default);
        OnlineBookingRequest Req(DateTimeOffset start, string phone) =>
            new(s.Service, person, start.ToString("O"), "Pessoa Meia-Noite", phone, null, true);

        var accepted = await booking.RequestAsync(
            target,
            Req(dayEndUtc.AddMinutes(-30), "917700001"),
            Guid.NewGuid().ToString("N"),
            null,
            default
        );
        Assert.Equal(dayEndUtc.AddMinutes(-30), accepted.StartsAt);
        Assert.Equal(dayEndUtc, accepted.EndsAt);

        await Assert.ThrowsAsync<ConflictException>(() =>
            booking.RequestAsync(
                target,
                Req(dayEndUtc.AddMinutes(-15), "917700002"),
                Guid.NewGuid().ToString("N"),
                null,
                default
            )
        );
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
        var s = await Configure(1);
        using var visitor = await AuthenticatePortalVisitorAsync(Anonymous(), s.Slug, PortalEmail());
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
        {
            response.Dispose();
        }

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(1, await db.Patients.CountAsync(x => x.Phone == "916000001"));
        Assert.Equal(1, await db.PublicBookingSubmissions.CountAsync(x => x.Key == key));
    }

    [PostgresFact]
    public async Task Public_home_shows_only_this_clinic_published_active_items_and_honours_hidden_sections()
    {
        var s = await Configure(1);
        using var staff = s.Staff;
        var marker = Guid.NewGuid().ToString("N")[..6];
        var unpublishedService = await Created(
            await Send(
                staff,
                HttpMethod.Post,
                "/api/services",
                new CreateService($"Não publicado {marker}", 30, 10)
            )
        );
        var shown = await Created(
            await Send(staff, HttpMethod.Post, "/api/equipment", new { name = $"Laser {marker}" })
        );
        using (
            var publish = await Send(
                staff,
                HttpMethod.Put,
                $"/api/equipment/{shown}",
                new
                {
                    name = $"Laser {marker}",
                    active = true,
                    version = 1,
                    published = true,
                    publicDescription = "Depilação",
                }
            )
        )
        {
            Assert.Equal(HttpStatusCode.OK, publish.StatusCode);
        }

        var unpublished = await Created(
            await Send(staff, HttpMethod.Post, "/api/equipment", new { name = $"Interna {marker}" })
        );
        var retired = await Created(
            await Send(
                staff,
                HttpMethod.Post,
                "/api/equipment",
                new { name = $"Antiga {marker}", published = true }
            )
        );
        var inactiveService = await Created(
            await Send(
                staff,
                HttpMethod.Post,
                "/api/services",
                new
                {
                    name = $"Inativo {marker}",
                    durationMinutes = 30,
                    price = 99,
                    description = "Não deve aparecer",
                    equipmentId = retired,
                }
            )
        );
        using (
            var retire = await Send(
                staff,
                HttpMethod.Put,
                $"/api/equipment/{retired}",
                new
                {
                    name = $"Antiga {marker}",
                    active = false,
                    version = 1,
                }
            )
        )
        {
            Assert.Equal(HttpStatusCode.OK, retire.StatusCode);
        }

        Guid foreignService;
        Guid foreignMachine;
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var other = new Domain.Entities.Clinic(Guid.NewGuid(), $"Outro {marker}");
            var service = new Domain.Entities.Service(other.Id, $"Alheio {marker}", 30, 10);
            var machine = new Domain.Entities.Equipment(other.Id, $"Alheia {marker}", true);
            db.AddRange(other, service, machine);
            // Simulates a corrupted or forged selection: ids of another clinic and an inactive service.
            var settings = await db.OnlineBookingSettings.SingleAsync(x => x.ClinicId == fixture.ClinicId);
            settings.Update(true, s.Slug, 0, 180, [s.Service, inactiveService, service.Id], "Bem-vindo");
            await db.SaveChangesAsync();
            foreignService = service.Id;
            foreignMachine = machine.Id;
        }

        var deactivate = await Send(
            staff,
            HttpMethod.Put,
            $"/api/services/{inactiveService}/active",
            new ChangeActive(false, 1)
        );
        Assert.Equal(HttpStatusCode.OK, deactivate.StatusCode);
        var deactivated = (await deactivate.Content.ReadFromJsonAsync<ServiceView>())!;
        Assert.False(deactivated.Active);
        Assert.Equal(
            HttpStatusCode.PreconditionFailed,
            (
                await Send(
                    staff,
                    HttpMethod.Put,
                    $"/api/services/{inactiveService}/active",
                    new ChangeActive(true, 1)
                )
            ).StatusCode
        );
        // Its machine is out of service: the service cannot come back.
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (
                await Send(
                    staff,
                    HttpMethod.Put,
                    $"/api/services/{inactiveService}/active",
                    new ChangeActive(true, deactivated.Version)
                )
            ).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (
                await Send(
                    staff,
                    HttpMethod.Put,
                    $"/api/services/{foreignService}/active",
                    new ChangeActive(false, 1)
                )
            ).StatusCode
        );

        var profileVersion = (
            await staff.GetFromJsonAsync<PublicProfileView>("/api/online-booking/profile")
        )!.Version;
        using (
            var saved = await Send(
                staff,
                HttpMethod.Put,
                "/api/online-booking/profile",
                new SavePublicProfile(
                    "Frase",
                    null,
                    "Rua A",
                    null,
                    "Faro",
                    "289000000",
                    null,
                    null,
                    ["Estacionamento"],
                    true,
                    true,
                    true,
                    true,
                    profileVersion
                )
            )
        )
        {
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        }

        using var visitor = Anonymous();
        var raw = await visitor.GetStringAsync($"/api/public/booking/{s.Slug}/home");
        var home = JsonDocument.Parse(raw).RootElement;
        var services = home.GetProperty("services")
            .EnumerateArray()
            .Select(x => x.GetProperty("id").GetGuid());
        Assert.Equal([s.Service], services);
        Assert.DoesNotContain(unpublishedService, services);
        var machines = home.GetProperty("equipment")
            .EnumerateArray()
            .Select(x => x.GetProperty("id").GetGuid());
        Assert.Contains(shown, machines);
        Assert.DoesNotContain(unpublished, machines);
        Assert.DoesNotContain(retired, machines);
        Assert.DoesNotContain(foreignMachine, machines);
        Assert.Equal(
            s.Practitioners,
            home.GetProperty("team").EnumerateArray().Select(x => x.GetProperty("id").GetGuid())
        );
        Assert.DoesNotContain("price", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Não deve aparecer", raw);

        // Enabling ShowPrices exposes the service price on /home; disabling omits it again.
        var withPricesVersion = (
            await staff.GetFromJsonAsync<PublicProfileView>("/api/online-booking/profile")
        )!.Version;
        using (
            var showPrices = await Send(
                staff,
                HttpMethod.Put,
                "/api/online-booking/profile",
                new SavePublicProfile(
                    "Frase",
                    null,
                    "Rua A",
                    null,
                    "Faro",
                    "289000000",
                    null,
                    null,
                    ["Estacionamento"],
                    true,
                    true,
                    true,
                    true,
                    withPricesVersion,
                    ShowPrices: true
                )
            )
        )
        {
            Assert.Equal(HttpStatusCode.OK, showPrices.StatusCode);
        }

        var withPricesProfile = (
            await staff.GetFromJsonAsync<PublicProfileView>("/api/online-booking/profile")
        )!;
        Assert.True(withPricesProfile.ShowPrices);
        var homeWithPrices = await visitor.GetFromJsonAsync<JsonElement>(
            $"/api/public/booking/{s.Slug}/home"
        );
        var pricedService = Assert.Single(homeWithPrices.GetProperty("services").EnumerateArray());
        Assert.True(pricedService.TryGetProperty("price", out var priceProp));
        Assert.True(priceProp.GetDecimal() > 0);

        var version = (
            await staff.GetFromJsonAsync<PublicProfileView>("/api/online-booking/profile")
        )!.Version;
        using (
            var hide = await Send(
                staff,
                HttpMethod.Put,
                "/api/online-booking/profile",
                new SavePublicProfile(
                    "Frase",
                    null,
                    "Rua A",
                    null,
                    "Faro",
                    "289000000",
                    null,
                    null,
                    [],
                    false,
                    false,
                    false,
                    false,
                    version
                )
            )
        )
        {
            Assert.Equal(HttpStatusCode.OK, hide.StatusCode);
        }

        var hidden = await visitor.GetFromJsonAsync<JsonElement>($"/api/public/booking/{s.Slug}/home");
        Assert.Equal(0, hidden.GetProperty("services").GetArrayLength());
        Assert.Equal(0, hidden.GetProperty("team").GetArrayLength());
        Assert.Equal(0, hidden.GetProperty("equipment").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, hidden.GetProperty("contacts").ValueKind);
        Assert.True(hidden.GetProperty("bookingAvailable").GetBoolean());
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await visitor.GetAsync("/api/public/booking/endereco-inexistente/home")).StatusCode
        );
    }

    [PostgresFact]
    public async Task Home_query_rechecks_the_resolved_address_after_the_slug_changes()
    {
        var s = await Configure(1);
        using var staff = s.Staff;
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var repository = new OnlineBookingRepository(
            scope.ServiceProvider.GetRequiredService<ApplicationDbContext>()
        );
        var target = await repository.FindEnabledBySlugAsync(s.Slug, default);
        Assert.NotNull(target);
        var newSlug = $"{s.Slug}-novo";
        using var renamed = await Send(
            staff,
            HttpMethod.Put,
            "/api/online-booking/settings",
            new SaveOnlineBookingSettings(
                true,
                newSlug,
                0,
                180,
                [s.Service],
                "Nova introdução",
                await SettingsVersion(staff)
            )
        );
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);

        Assert.Null(await repository.GetEnabledHomeAsync(target.ClinicId, s.Slug, default));
        var newHome = await repository.GetEnabledHomeAsync(target.ClinicId, newSlug, default);
        Assert.NotNull(newHome);
        Assert.Equal("Nova introdução", newHome.Intro);
    }

    [PostgresFact]
    public async Task Staff_can_disable_the_page_with_a_previously_published_service_that_is_now_inactive()
    {
        var s = await Configure(1);
        using var staff = s.Staff;
        using var visitor = Anonymous();
        var bookingUrl = $"/api/public/booking/{s.Slug}";
        var published = (await visitor.GetFromJsonAsync<PublicBookingPage>(bookingUrl))!;
        Assert.Equal(s.Service, Assert.Single(published.Services).Id);

        using var deactivated = await Send(
            staff,
            HttpMethod.Put,
            $"/api/services/{s.Service}/active",
            new ChangeActive(false, 1)
        );
        Assert.Equal(HttpStatusCode.OK, deactivated.StatusCode);
        var current = (
            await staff.GetFromJsonAsync<OnlineBookingSettingsView>("/api/online-booking/settings")
        )!;
        Assert.Equal([s.Service], current.ServiceIds);
        var page = (await visitor.GetFromJsonAsync<PublicBookingPage>(bookingUrl))!;
        Assert.Empty(page.Services);

        using var response = await Send(
            staff,
            HttpMethod.Put,
            "/api/online-booking/settings",
            new SaveOnlineBookingSettings(
                false,
                current.Slug,
                current.MinNoticeHours,
                current.MaxDaysAhead,
                current.ServiceIds,
                current.Intro,
                current.Version,
                current.PrivacyNotice ?? ""
            )
        );
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var saved = (await response.Content.ReadFromJsonAsync<OnlineBookingSettingsView>())!;
        Assert.False(saved.Enabled);
        Assert.Equal(current.ServiceIds, saved.ServiceIds);
        Assert.Equal(current.Version + 1, saved.Version);
        using var disabled = await visitor.GetAsync($"/api/public/booking/{s.Slug}/home");
        Assert.Equal(HttpStatusCode.NotFound, disabled.StatusCode);
    }

    [PostgresFact]
    public async Task Archived_service_type_stays_on_existing_services_but_cannot_be_newly_assigned()
    {
        var s = await Configure(1);
        using var staff = s.Staff;
        var marker = Guid.NewGuid().ToString("N")[..6];
        var typeResponse = await Send(
            staff,
            HttpMethod.Post,
            "/api/catalog-types",
            new CreateCatalogType("Service", $"Arquivo {marker}")
        );
        var type = (await typeResponse.Content.ReadFromJsonAsync<CatalogTypeView>())!;
        var kept = (
            await (
                await Send(
                    staff,
                    HttpMethod.Post,
                    "/api/services",
                    new CreateService($"Com tipo {marker}", 30, 20, type.Id)
                )
            ).Content.ReadFromJsonAsync<ServiceView>()
        )!;
        var plain = (
            await (
                await Send(
                    staff,
                    HttpMethod.Post,
                    "/api/services",
                    new CreateService($"Sem tipo {marker}", 30, 20)
                )
            ).Content.ReadFromJsonAsync<ServiceView>()
        )!;
        var archive = await Send(
            staff,
            HttpMethod.Put,
            $"/api/catalog-types/{type.Id}/active",
            new ChangeActive(false, type.Version)
        );
        Assert.Equal(HttpStatusCode.OK, archive.StatusCode);
        Assert.False((await archive.Content.ReadFromJsonAsync<CatalogTypeView>())!.Active);
        using var retained = await Send(
            staff,
            HttpMethod.Put,
            $"/api/services/{kept.Id}",
            new UpdateService($"Com tipo {marker} 2", 30, 20, type.Id, kept.Version)
        );
        Assert.Equal(HttpStatusCode.OK, retained.StatusCode);
        Assert.Equal(type.Id, (await retained.Content.ReadFromJsonAsync<ServiceView>())!.TypeId);
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (
                await Send(
                    staff,
                    HttpMethod.Put,
                    $"/api/services/{plain.Id}",
                    new UpdateService(plain.Name, 30, 20, type.Id, plain.Version)
                )
            ).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (
                await Send(
                    staff,
                    HttpMethod.Post,
                    "/api/services",
                    new CreateService($"Novo {marker}", 30, 20, type.Id)
                )
            ).StatusCode
        );
        var types = await staff.GetFromJsonAsync<CatalogTypeView[]>("/api/catalog-types");
        Assert.False(types!.Single(x => x.Id == type.Id).Active);
    }

    [PostgresFact]
    public async Task Public_photo_visibility_checks_a_single_bookable_subject_per_clinic()
    {
        var clinic = fixture.ClinicId;
        var marker = Guid.NewGuid().ToString("N")[..8];
        var png = new byte[] { 137, 80, 78, 71 };

        var visible = await FixtureStaffProvisioning.PractitionerAccountAsync(fixture, $"Visivel {marker}");
        var noHours = await FixtureStaffProvisioning.PractitionerAccountAsync(
            fixture,
            $"Sem horario {marker}"
        );
        var unenforced = await FixtureStaffProvisioning.PractitionerAccountAsync(
            fixture,
            $"Nao imposto {marker}"
        );
        var inactiveStaff = await FixtureStaffProvisioning.PractitionerAccountAsync(
            fixture,
            $"Equipa inativa {marker}"
        );
        var draftPhoto = await FixtureStaffProvisioning.PractitionerAccountAsync(
            fixture,
            $"Foto rascunho {marker}"
        );
        var sharedSubject = await FixtureStaffProvisioning.PractitionerAccountAsync(
            fixture,
            $"Sujeito partilhado {marker}"
        );

        // A second clinic of the same organization: its rows must stay invisible to the first clinic.
        var otherClinic = Guid.NewGuid();
        Guid organization;
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            organization = await db
                .ClinicOrganizations.Where(x => x.ClinicId == clinic)
                .Select(x => x.OrganizationId)
                .SingleAsync();
            db.AddRange(
                new Domain.Entities.Clinic(otherClinic, $"Outro gabinete {marker}"),
                new Domain.Entities.ClinicOrganization(otherClinic, organization)
            );
            await db.SaveChangesAsync();
        }
        var otherPractitioner = await FixtureStaffProvisioning.PractitionerAccountAsync(
            fixture,
            $"Outro gabinete {marker}",
            otherClinic
        );

        var machine = new Domain.Entities.Equipment(clinic, $"Laser {marker}", published: true);
        var draftMachine = new Domain.Entities.Equipment(clinic, $"Rascunho {marker}", published: false);
        var inactiveMachine = new Domain.Entities.Equipment(clinic, $"Inativa {marker}", published: true);
        inactiveMachine.Update(inactiveMachine.Name, false, true, null);
        var noPhotoMachine = new Domain.Entities.Equipment(clinic, $"Sem foto {marker}", published: true);
        var draftPhotoMachine = new Domain.Entities.Equipment(
            clinic,
            $"Foto rascunho {marker}",
            published: true
        );
        var otherMachine = new Domain.Entities.Equipment(
            otherClinic,
            $"Laser outro {marker}",
            published: true
        );

        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var enforced = new AvailabilityDefinition(true, [new WeeklyWindow(1, 540, 720)], [], 0);
            db.PractitionerAvailability.AddRange(
                new PractitionerAvailability(clinic, visible.PractitionerId, "Europe/Lisbon", enforced),
                new PractitionerAvailability(
                    clinic,
                    unenforced.PractitionerId,
                    "Europe/Lisbon",
                    enforced with
                    {
                        Enforced = false,
                    }
                ),
                new PractitionerAvailability(clinic, inactiveStaff.PractitionerId, "Europe/Lisbon", enforced),
                new PractitionerAvailability(clinic, draftPhoto.PractitionerId, "Europe/Lisbon", enforced),
                new PractitionerAvailability(clinic, sharedSubject.PractitionerId, "Europe/Lisbon", enforced),
                new PractitionerAvailability(
                    otherClinic,
                    otherPractitioner.PractitionerId,
                    "Europe/Lisbon",
                    enforced
                )
            );
            var staff = await db.StaffMembers.SingleAsync(x => x.Id == inactiveStaff.StaffMemberId);
            staff.Change(staff.Name, false, 0);

            Domain.Entities.OnlineBookingPhoto Photo(Guid owner, Guid subject, bool published)
            {
                var photo = new Domain.Entities.OnlineBookingPhoto(owner, subject);
                photo.Update(png, published);
                return photo;
            }

            db.AddRange(
                machine,
                draftMachine,
                inactiveMachine,
                noPhotoMachine,
                draftPhotoMachine,
                otherMachine,
                Photo(clinic, visible.PractitionerId, true),
                Photo(clinic, noHours.PractitionerId, true),
                Photo(clinic, unenforced.PractitionerId, true),
                Photo(clinic, inactiveStaff.PractitionerId, true),
                Photo(clinic, draftPhoto.PractitionerId, false),
                Photo(otherClinic, otherPractitioner.PractitionerId, true),
                Photo(otherClinic, sharedSubject.PractitionerId, true),
                Photo(clinic, machine.Id, true),
                Photo(clinic, draftMachine.Id, true),
                Photo(clinic, inactiveMachine.Id, true),
                Photo(clinic, draftPhotoMachine.Id, false),
                Photo(otherClinic, otherMachine.Id, true)
            );
            await db.SaveChangesAsync();
        }

        var counter = new PhotoVisibilitySql();
        await using var instrumented = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(fixture.Connection)
                .AddInterceptors(counter)
                .Options
        );
        var repository = new OnlineBookingRepository(instrumented);
        var ct = CancellationToken.None;

        Assert.True(
            await repository.IsPublicPractitionerPhotoVisibleAsync(clinic, visible.PractitionerId, ct)
        );
        Assert.False(
            await repository.IsPublicPractitionerPhotoVisibleAsync(clinic, noHours.PractitionerId, ct)
        );
        Assert.False(
            await repository.IsPublicPractitionerPhotoVisibleAsync(clinic, unenforced.PractitionerId, ct)
        );
        Assert.False(
            await repository.IsPublicPractitionerPhotoVisibleAsync(clinic, inactiveStaff.PractitionerId, ct)
        );
        Assert.False(
            await repository.IsPublicPractitionerPhotoVisibleAsync(clinic, draftPhoto.PractitionerId, ct)
        );
        Assert.False(await repository.IsPublicPractitionerPhotoVisibleAsync(clinic, Guid.NewGuid(), ct));

        Assert.True(await repository.IsPublicEquipmentPhotoVisibleAsync(clinic, machine.Id, ct));
        Assert.False(await repository.IsPublicEquipmentPhotoVisibleAsync(clinic, draftMachine.Id, ct));
        Assert.False(await repository.IsPublicEquipmentPhotoVisibleAsync(clinic, inactiveMachine.Id, ct));
        Assert.False(await repository.IsPublicEquipmentPhotoVisibleAsync(clinic, noPhotoMachine.Id, ct));
        Assert.False(await repository.IsPublicEquipmentPhotoVisibleAsync(clinic, draftPhotoMachine.Id, ct));
        Assert.False(await repository.IsPublicEquipmentPhotoVisibleAsync(clinic, Guid.NewGuid(), ct));

        // Tenant isolation runs both ways: each clinic sees only its own published subjects.
        Assert.False(
            await repository.IsPublicPractitionerPhotoVisibleAsync(
                clinic,
                otherPractitioner.PractitionerId,
                ct
            )
        );
        Assert.True(
            await repository.IsPublicPractitionerPhotoVisibleAsync(
                otherClinic,
                otherPractitioner.PractitionerId,
                ct
            )
        );
        Assert.False(await repository.IsPublicEquipmentPhotoVisibleAsync(clinic, otherMachine.Id, ct));
        Assert.True(await repository.IsPublicEquipmentPhotoVisibleAsync(otherClinic, otherMachine.Id, ct));

        // A foreign-clinic photo row cannot make a local bookable subject visible by sharing its ID.
        Assert.False(
            await repository.IsPublicPractitionerPhotoVisibleAsync(clinic, sharedSubject.PractitionerId, ct)
        );
        Assert.Null(await repository.GetVisiblePublicPhotoAsync(clinic, sharedSubject.PractitionerId, ct));

        // Point checks are single EXISTS probes: no catalog scan, no slug lookup, no ordering.
        counter.Reads.Clear();
        Assert.True(
            await repository.IsPublicPractitionerPhotoVisibleAsync(clinic, visible.PractitionerId, ct)
        );
        var practitionerSql = Assert.Single(counter.Reads);
        Assert.Contains("EXISTS", practitionerSql);
        Assert.DoesNotContain("Slug", practitionerSql);
        Assert.DoesNotContain("ORDER BY", practitionerSql);

        counter.Reads.Clear();
        Assert.True(await repository.IsPublicEquipmentPhotoVisibleAsync(clinic, machine.Id, ct));
        var equipmentSql = Assert.Single(counter.Reads);
        Assert.Contains("EXISTS", equipmentSql);
        Assert.DoesNotContain("Slug", equipmentSql);
        Assert.DoesNotContain("ORDER BY", equipmentSql);

        counter.Reads.Clear();
        var publicPhoto = await repository.GetVisiblePublicPhotoAsync(clinic, visible.PractitionerId, ct);
        Assert.Equal(png, publicPhoto);
        var photoSql = Assert.Single(counter.Reads);
        Assert.Contains("EXISTS", photoSql);
        Assert.DoesNotContain("Slug", photoSql);
        Assert.DoesNotContain("ORDER BY", photoSql);
    }

    private sealed class PhotoVisibilitySql : DbCommandInterceptor
    {
        public List<string> Reads { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken ct = default
        )
        {
            if (command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
                Reads.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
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
            {
                old.Deactivate();
            }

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
        {
            day = day.AddDays(1);
        }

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
        return new Setup(staff, slug, service, people, day);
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
        var s = await Configure(1);
        using var visitor = await AuthenticatePortalVisitorAsync(Anonymous(), s.Slug, PortalEmail());
        var existing = await NewPatient(s.Staff, "Cliente Habitual", "+351917000001");
        var slot = (await Slots(visitor, s, null))[0];

        using (var created = await Request(visitor, s, slot, null, "917000001"))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }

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
        {
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        }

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
        var s = await Configure(2);
        using var visitor = await AuthenticatePortalVisitorAsync(Anonymous(), s.Slug, PortalEmail());
        var existing = await NewPatient(s.Staff, "Cliente Ocupado", "+351917000002");
        var slot = (await Slots(visitor, s, null))[0];
        using (var first = await Request(visitor, s, slot, s.Practitioners[0], "917000002"))
        {
            Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        }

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
        {
            Assert.Equal(HttpStatusCode.OK, taken.StatusCode);
        }

        using (var second = await Request(visitor, s, slot, s.Practitioners[1], "917000002"))
        {
            Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        }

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

    [PostgresFact]
    public async Task Anonymous_visitors_read_the_page_but_cannot_submit_requests()
    {
        var s = await Configure(1);
        using var visitor = Anonymous();
        var slot = (await Slots(visitor, s, null))[0];
        var body = new OnlineBookingRequest(
            s.Service,
            null,
            slot.ToString("O"),
            "Visitante Sem Conta",
            "919000099",
            null,
            true
        );
        foreach (
            var url in new[]
            {
                $"/api/public/booking/{s.Slug}/requests",
                $"/api/patient-portal/session/{s.Slug}/requests",
            }
        )
        {
            using var response = await Send(visitor, HttpMethod.Post, url, body, Guid.NewGuid().ToString());
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await visitor.GetAsync($"/api/patient-portal/session/{s.Slug}")).StatusCode
        );
        Assert.Empty(await PendingFrom(s, "919000099"));
    }

    [PostgresFact]
    public async Task Portal_session_contact_only_describes_the_owners_pending_request()
    {
        var s = await Configure(1);
        var email = PortalEmail();
        using var visitor = await AuthenticatePortalVisitorAsync(Anonymous(), s.Slug, email);
        var slots = await Slots(visitor, s, null);

        async Task<(string? Name, string? Phone, string? Email)> ContactAsync(HttpClient client, string slug)
        {
            var session = await client.GetFromJsonAsync<JsonElement>($"/api/patient-portal/session/{slug}");
            var contact = session.GetProperty("contact");
            return (
                contact.GetProperty("name").ValueKind == JsonValueKind.Null
                    ? null
                    : contact.GetProperty("name").GetString(),
                contact.GetProperty("phone").ValueKind == JsonValueKind.Null
                    ? null
                    : contact.GetProperty("phone").GetString(),
                contact.GetProperty("email").ValueKind == JsonValueKind.Null
                    ? null
                    : contact.GetProperty("email").GetString()
            );
        }

        async Task AssertContactAsync(HttpClient client, string slug, string? name, string? phone)
        {
            var contact = await ContactAsync(client, slug);
            Assert.Equal(name, contact.Name);
            Assert.Equal(phone, contact.Phone);
            Assert.Equal(email, contact.Email);
        }

        await AssertContactAsync(visitor, s.Slug, null, null);

        const string approvedPhone = "912000030";
        using (var created = await Request(visitor, s, slots[0], null, approvedPhone))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }

        await AssertContactAsync(visitor, s.Slug, $"Paciente Online {approvedPhone}", approvedPhone);

        // A second clinic of the same company never sees this account's pending contact.
        var marker = Guid.NewGuid().ToString("N")[..8];
        var otherSlug = "outro-" + marker;
        Guid otherClinic;
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var organization = await db
                .ClinicOrganizations.Where(x => x.ClinicId == fixture.ClinicId)
                .Select(x => x.OrganizationId)
                .SingleAsync();
            var other = new Domain.Entities.Clinic(Guid.NewGuid(), $"Outro gabinete {marker}");
            var service = new Domain.Entities.Service(other.Id, $"Serviço {marker}", 30, 10);
            var settings = new Domain.Entities.OnlineBookingSettings(other.Id, otherSlug);
            settings.Update(true, otherSlug, 0, 180, [service.Id], null);
            db.AddRange(
                other,
                new Domain.Entities.ClinicOrganization(other.Id, organization),
                service,
                settings
            );
            await db.SaveChangesAsync();
            otherClinic = other.Id;
        }

        using var foreign = await AuthenticatePortalVisitorAsync(Anonymous(), otherSlug, email, otherClinic);
        await AssertContactAsync(foreign, otherSlug, null, null);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await visitor.GetAsync($"/api/patient-portal/session/{otherSlug}")).StatusCode
        );

        var queued = Assert.Single(await PendingFrom(s, approvedPhone));
        using var approved = await Send(
            s.Staff,
            HttpMethod.Post,
            $"/api/online-booking/requests/{queued.GetProperty("id").GetGuid()}/approve",
            null,
            version: queued.GetProperty("version").GetInt32()
        );
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        await AssertContactAsync(visitor, s.Slug, null, null);

        // The approved request holds its slot for the whole service duration; pending ones do not.
        const string expiredPhone = "912000031";
        var expiredSlot = slots.First(x => x >= slots[0].AddMinutes(30));
        using (var created = await Request(visitor, s, expiredSlot, null, expiredPhone))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }

        await AssertContactAsync(visitor, s.Slug, $"Paciente Online {expiredPhone}", expiredPhone);
        var expiring = Assert.Single(await PendingFrom(s, expiredPhone));
        var expiringId = expiring.GetProperty("id").GetGuid();
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE \"Appointments\" SET \"OnlineRequestExpiresAt\" = CURRENT_TIMESTAMP - interval '1 minute' WHERE \"Id\" = {expiringId}"
            );
        }

        await AssertContactAsync(visitor, s.Slug, null, null);

        const string inactivePhone = "912000032";
        using (var created = await Request(visitor, s, slots[2], null, inactivePhone))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }

        var inactive = Assert.Single(await PendingFrom(s, inactivePhone));
        var inactivePatient = inactive.GetProperty("patientId").GetGuid();
        var record = await s.Staff.GetFromJsonAsync<PatientView>($"/api/patients/{inactivePatient}");
        using var archive = await Send(
            s.Staff,
            HttpMethod.Put,
            $"/api/patients/{inactivePatient}/active",
            new ChangeActive(false, record!.Version)
        );
        Assert.Equal(HttpStatusCode.OK, archive.StatusCode);
        await AssertContactAsync(visitor, s.Slug, null, null);

        const string anonymizedPhone = "912000033";
        using (var created = await Request(visitor, s, slots[3], null, anonymizedPhone))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }

        var anonymized = Assert.Single(await PendingFrom(s, anonymizedPhone));
        var anonymizedPatient = anonymized.GetProperty("patientId").GetGuid();
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            // Erasure through the API is refused while the request still holds a future slot;
            // the test isolates the contact filter, not the erasure workflow.
            var patient = await db.Patients.SingleAsync(x => x.Id == anonymizedPatient);
            patient.Anonymize("Paciente anonimizado");
            await db.SaveChangesAsync();
        }

        await AssertContactAsync(visitor, s.Slug, null, null);
    }

    private static async Task<Guid> NewPatient(HttpClient staff, string name, string phone)
    {
        using var created = await Send(staff, HttpMethod.Post, "/api/patients", new { name, phone });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private HttpClient Anonymous()
    {
        return fixture.Client();
    }

    private static string PortalEmail()
    {
        return $"portal-{Guid.NewGuid():N}@example.invalid";
    }

    // Mints the sign-in link through the real identity store, then redeems it over HTTP.
    private async Task<HttpClient> AuthenticatePortalVisitorAsync(
        HttpClient visitor,
        string slug,
        string email,
        Guid? clinicId = null
    )
    {
        var token = Convert
            .ToBase64String(RandomNumberGenerator.GetBytes(32))
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var identity = scope.ServiceProvider.GetRequiredService<IPatientPortalIdentity>();
            Assert.True(await identity.IssueLinkAsync(clinicId ?? fixture.ClinicId, email, token, default));
        }

        using var redeem = await Send(
            visitor,
            HttpMethod.Post,
            $"/api/patient-portal/session/{slug}/redeem",
            new { token }
        );
        Assert.Equal(HttpStatusCode.NoContent, redeem.StatusCode);
        return visitor;
    }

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
    )
    {
        return Send(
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
            Guid.NewGuid().ToString()
        );
    }

    internal static async Task<HttpResponseMessage> Send(
        HttpClient client,
        HttpMethod method,
        string url,
        object? body,
        string? key = null,
        int? version = null
    )
    {
        var request = new HttpRequestMessage(method, url)
        {
            Content = body is null ? null : JsonContent.Create(body),
        };
        request.Headers.Add("X-CSRF-TOKEN", await CsrfTokenAsync(client, url));
        if (key is not null)
        {
            request.Headers.Add("Idempotency-Key", key);
        }

        if (version is not null)
        {
            request.Headers.Add("If-Match", $"\"{version}\"");
        }

        return await client.SendAsync(request);
    }

    // Portal endpoints authenticate with their own scheme and the antiforgery token is bound to that
    // user, so /api/auth/csrf (staff or anonymous) is rejected there; the portal session issues its own.
    // The token is not slug-bound: when the session endpoint is unreachable (booking paused and page
    // unpublished) the last token issued to this client is still valid.
    private static readonly ConditionalWeakTable<HttpClient, PortalCsrf> PortalTokens = new();

    private sealed class PortalCsrf
    {
        public string? Token { get; set; }
    }

    private static async Task<string?> CsrfTokenAsync(HttpClient client, string url)
    {
        if (PortalSlug(url) is { } slug)
        {
            var cache = PortalTokens.GetValue(client, _ => new PortalCsrf());
            using var session = await client.GetAsync($"/api/patient-portal/session/{slug}");
            if (session.IsSuccessStatusCode)
            {
                var view = await session.Content.ReadFromJsonAsync<PatientPortalSessionView>();
                if (!string.IsNullOrEmpty(view?.Token))
                {
                    cache.Token = view.Token;
                    return view.Token;
                }
            }

            if (cache.Token is { } cached)
            {
                return cached;
            }
        }

        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        return csrf.GetProperty("token").GetString();
    }

    private static string? PortalSlug(string url)
    {
        var segments = url.Split('?', '#')[0].Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 4 || segments[0] != "api")
        {
            return null;
        }

        return segments[1] switch
        {
            "patient-portal" when segments[2] == "session" => segments[3],
            "public" when segments[2] == "booking" && segments.Length > 4 => segments[3],
            _ => null,
        };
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
