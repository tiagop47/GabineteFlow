using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Scheduling.Availability;
using GabineteFlow.Scheduling.SmartScheduling;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace GabineteFlow.Api.Integration.Tests;

// A service may require one specific machine. Two practitioners free at the same time must not both use it:
// manual booking, reschedule, online approval and slot search all honour the machine, and the database
// constraint is the final arbiter under concurrency.
public sealed class EquipmentConflictTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string Busy = "A máquina deste serviço já está ocupada neste horário.";

    private const string Inactive =
        "A máquina deste serviço está desativada. Escolha outro horário ou serviço.";

    [PostgresFact]
    public async Task Machine_only_sessions_and_a_normal_appointment_can_share_the_responsible_practitioner()
    {
        var s = await Seed("2032-03-08", patients: 4, cleanupMinutes: 5, machineOnly: true);
        var secondMachine = await Created(
            await Send(s.Client, HttpMethod.Post, "/api/equipment", new { name = "Solário B" })
        );
        var secondService = await Created(
            await Send(
                s.Client,
                HttpMethod.Post,
                "/api/services",
                new
                {
                    name = "Solário B",
                    durationMinutes = 20,
                    price = 20,
                    equipmentId = secondMachine,
                    occupiesPractitioner = false,
                }
            )
        );
        var practitioner = s.Practitioners[0];
        await Read(await Book(s, practitioner, s.Patients[0], s.MachineService, "10:00"));
        Assert.Contains(At(s.Day, "10:00"), await Starts(s, practitioner, secondService));
        Assert.Contains(At(s.Day, "10:00"), await Starts(s, practitioner, s.PlainService));
        var machineSlots = await Starts(s, practitioner, s.MachineService);
        Assert.DoesNotContain(At(s.Day, "09:40"), machineSlots);
        Assert.DoesNotContain(At(s.Day, "10:20"), machineSlots);
        Assert.Contains(At(s.Day, "10:25"), machineSlots);

        await Read(await Book(s, practitioner, s.Patients[1], secondService, "10:00"));
        await Read(await Book(s, practitioner, s.Patients[2], s.PlainService, "10:00"));
        Assert.DoesNotContain(At(s.Day, "10:00"), await Starts(s, practitioner, s.PlainService));
        var normalClash = await Book(s, practitioner, s.Patients[3], s.PlainService, "10:00");
        Assert.Equal(HttpStatusCode.Conflict, normalClash.StatusCode);
        var cleaning = await Book(s, practitioner, s.Patients[3], s.MachineService, "10:20");
        Assert.Equal(HttpStatusCode.Conflict, cleaning.StatusCode);
        Assert.Contains(Busy, await cleaning.Content.ReadAsStringAsync());
        await Read(await Book(s, practitioner, s.Patients[3], s.MachineService, "10:25"));
    }

    [PostgresFact]
    public async Task Concurrent_machine_only_sessions_overlapping_only_in_cleanup_leave_one_winner()
    {
        var s = await Seed("2032-03-09", cleanupMinutes: 5, machineOnly: true);
        var responses = await Task.WhenAll(
            Book(s, s.Practitioners[0], s.Patients[0], s.MachineService, "10:00"),
            Book(s, s.Practitioners[1], s.Patients[1], s.MachineService, "10:20")
        );
        Assert.Single(responses, x => x.StatusCode == HttpStatusCode.Created);
        var rejected = Assert.Single(responses, x => x.StatusCode == HttpStatusCode.Conflict);
        Assert.Contains(Busy, await rejected.Content.ReadAsStringAsync());
        var appointments = await s.Client.GetFromJsonAsync<JsonElement>(
            $"/api/appointments?from={Uri.EscapeDataString(At(s.Day, "08:00"))}&to={Uri.EscapeDataString(At(s.Day, "18:00"))}"
        );
        Assert.Single(appointments.EnumerateArray());
    }

    [PostgresFact]
    public async Task Increasing_machine_cleanup_blocks_bookings_after_an_existing_session()
    {
        var s = await Seed("2032-03-13", cleanupMinutes: 5, machineOnly: true);
        var practitioner = s.Practitioners[0];
        await Read(await Book(s, practitioner, s.Patients[0], s.MachineService, "10:00"));

        using var updated = await UpdateCleanup(s, 15);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        using var blocked = await Book(s, practitioner, s.Patients[1], s.MachineService, "10:25");
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Contains(Busy, await blocked.Content.ReadAsStringAsync());
        await Read(await Book(s, practitioner, s.Patients[1], s.MachineService, "10:35"));
    }

    [PostgresFact]
    public async Task Conflicting_machine_cleanup_increase_rolls_back_the_configuration_and_all_sessions()
    {
        var s = await Seed("2032-03-11", cleanupMinutes: 5, machineOnly: true);
        var practitioner = s.Practitioners[0];
        await Read(await Book(s, practitioner, s.Patients[0], s.MachineService, "09:00"));
        await Read(await Book(s, practitioner, s.Patients[0], s.MachineService, "10:00"));
        await Read(await Book(s, practitioner, s.Patients[1], s.MachineService, "10:25"));
        var before = await GetMachine(s);

        using var updated = await UpdateCleanup(s, 15);
        Assert.Equal(HttpStatusCode.Conflict, updated.StatusCode);
        var message = await updated.Content.ReadAsStringAsync();
        Assert.Contains("A nova limpeza", message);
        Assert.DoesNotContain("Paciente", message);
        Assert.Equal(before.GetRawText(), (await GetMachine(s)).GetRawText());
        await Read(await Book(s, practitioner, s.Patients[2], s.MachineService, "09:25"));
    }

    [PostgresFact]
    public async Task Decreasing_machine_cleanup_frees_an_existing_sessions_slot()
    {
        var s = await Seed("2032-03-12", cleanupMinutes: 15, machineOnly: true);
        var practitioner = s.Practitioners[0];
        await Read(await Book(s, practitioner, s.Patients[0], s.MachineService, "10:00"));
        Assert.DoesNotContain(At(s.Day, "10:25"), await Starts(s, practitioner, s.MachineService));

        using var updated = await UpdateCleanup(s, 5);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Contains(At(s.Day, "10:25"), await Starts(s, practitioner, s.MachineService));
        await Read(await Book(s, practitioner, s.Patients[1], s.MachineService, "10:25"));
    }

    [PostgresFact]
    public async Task Waitlist_vacancy_is_unavailable_while_another_session_is_cleaning_the_machine()
    {
        var s = await Seed(
            DateTime.UtcNow.AddDays(5).ToString("yyyy-MM-dd"),
            cleanupMinutes: 5,
            machineOnly: true
        );
        var practitioner = s.Practitioners[0];
        var vacancy = await Read(await Book(s, practitioner, s.Patients[0], s.MachineService, "10:20"));
        using var cancelled = await Send(
            s.Client,
            HttpMethod.Post,
            $"/api/appointments/{vacancy.Id}/cancel",
            null,
            version: vacancy.Version
        );
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        const string vacancies = "/api/smart-scheduling/vacancies";
        var suggestions = $"{vacancies}/{vacancy.Id}/suggestions";
        Assert.Contains(
            (await s.Client.GetFromJsonAsync<VacancyView[]>(vacancies))!,
            x => x.Id == vacancy.Id
        );
        using var available = await s.Client.GetAsync(suggestions);
        Assert.Equal(HttpStatusCode.OK, available.StatusCode);

        await Read(await Book(s, practitioner, s.Patients[1], s.MachineService, "10:00"));

        Assert.DoesNotContain(
            (await s.Client.GetFromJsonAsync<VacancyView[]>(vacancies))!,
            x => x.Id == vacancy.Id
        );
        using var occupied = await s.Client.GetAsync(suggestions);
        Assert.Equal(HttpStatusCode.Conflict, occupied.StatusCode);
    }

    [PostgresFact]
    public async Task Waitlist_vacancy_honours_its_own_machine_cleanup_and_machine_state()
    {
        var s = await Seed(
            DateTime.UtcNow.AddDays(6).ToString("yyyy-MM-dd"),
            cleanupMinutes: 5,
            machineOnly: true
        );
        var practitioner = s.Practitioners[0];
        var vacancy = await Read(await Book(s, practitioner, s.Patients[0], s.MachineService, "10:00"));
        using (
            var cancelled = await Send(
                s.Client,
                HttpMethod.Post,
                $"/api/appointments/{vacancy.Id}/cancel",
                null,
                version: vacancy.Version
            )
        )
        {
            Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        }

        const string vacancies = "/api/smart-scheduling/vacancies";
        var suggestions = $"{vacancies}/{vacancy.Id}/suggestions";
        Assert.Contains(
            (await s.Client.GetFromJsonAsync<VacancyView[]>(vacancies))!,
            x => x.Id == vacancy.Id
        );
        using (var available = await s.Client.GetAsync(suggestions))
        {
            Assert.Equal(HttpStatusCode.OK, available.StatusCode);
        }

        // Booking at 10:20 overlaps the 10:00-10:20 vacancy's own 5-minute cleanup (until 10:25).
        var following = await Read(await Book(s, practitioner, s.Patients[1], s.MachineService, "10:20"));
        Assert.DoesNotContain(
            (await s.Client.GetFromJsonAsync<VacancyView[]>(vacancies))!,
            x => x.Id == vacancy.Id
        );
        using (var blockedByCleanup = await s.Client.GetAsync(suggestions))
        {
            Assert.Equal(HttpStatusCode.Conflict, blockedByCleanup.StatusCode);
        }

        // Removing the following booking frees the vacancy again.
        using (
            var freed = await Send(
                s.Client,
                HttpMethod.Post,
                $"/api/appointments/{following.Id}/cancel",
                null,
                version: following.Version
            )
        )
        {
            Assert.Equal(HttpStatusCode.OK, freed.StatusCode);
        }

        Assert.Contains(
            (await s.Client.GetFromJsonAsync<VacancyView[]>(vacancies))!,
            x => x.Id == vacancy.Id
        );

        // Machine in maintenance hides the vacancy and rejects suggestions.
        var machine = await GetMachine(s);
        using (
            var maintenance = await Send(
                s.Client,
                HttpMethod.Put,
                $"/api/equipment/{s.Machine}",
                new
                {
                    name = s.MachineName,
                    active = true,
                    inMaintenance = true,
                    cleanupMinutes = 5,
                    version = machine.GetProperty("version").GetInt32(),
                }
            )
        )
        {
            Assert.Equal(HttpStatusCode.OK, maintenance.StatusCode);
        }

        Assert.DoesNotContain(
            (await s.Client.GetFromJsonAsync<VacancyView[]>(vacancies))!,
            x => x.Id == vacancy.Id
        );
        using (var inMaintenance = await s.Client.GetAsync(suggestions))
        {
            Assert.Equal(HttpStatusCode.Conflict, inMaintenance.StatusCode);
        }

        // Deactivated machine also hides the vacancy and rejects suggestions.
        machine = await GetMachine(s);
        using (
            var deactivated = await Send(
                s.Client,
                HttpMethod.Put,
                $"/api/equipment/{s.Machine}",
                new
                {
                    name = s.MachineName,
                    active = false,
                    inMaintenance = false,
                    cleanupMinutes = 5,
                    version = machine.GetProperty("version").GetInt32(),
                }
            )
        )
        {
            Assert.Equal(HttpStatusCode.OK, deactivated.StatusCode);
        }

        Assert.DoesNotContain(
            (await s.Client.GetFromJsonAsync<VacancyView[]>(vacancies))!,
            x => x.Id == vacancy.Id
        );
        using (var inactive = await s.Client.GetAsync(suggestions))
        {
            Assert.Equal(HttpStatusCode.Conflict, inactive.StatusCode);
        }
    }

    [PostgresFact]
    public async Task Updating_machine_cleanup_leaves_pending_online_requests_untouched()
    {
        var day = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(9));
        var s = await Seed(day.ToString("yyyy-MM-dd"), patients: 2, cleanupMinutes: 0, machineOnly: true);
        var practitioner = s.Practitioners[0];
        using (
            var hours = await Send(
                s.Client,
                HttpMethod.Put,
                $"/api/practitioners/{practitioner}/availability",
                new AvailabilityDefinition(
                    true,
                    [new WeeklyWindow((int)day.DayOfWeek, 9 * 60, 12 * 60)],
                    [],
                    0
                )
            )
        )
        {
            Assert.Equal(HttpStatusCode.OK, hours.StatusCode);
        }

        const string slug = "solarios-pendentes";
        var current = await s.Client.GetAsync("/api/online-booking/settings");
        var body = await current.Content.ReadAsStringAsync();
        var version =
            current.StatusCode == HttpStatusCode.OK && body.Trim() is { Length: > 0 } text && text != "null"
                ? JsonSerializer.Deserialize<JsonElement>(text).GetProperty("version").GetInt32()
                : 0;
        using (
            var settings = await Send(
                s.Client,
                HttpMethod.Put,
                "/api/online-booking/settings",
                new SaveOnlineBookingSettings(true, slug, 0, 30, [s.MachineService], null, version)
            )
        )
        {
            Assert.True(settings.StatusCode == HttpStatusCode.OK, await settings.Content.ReadAsStringAsync());
        }

        var visitor = fixture.Client();
        var opening = (
            await visitor.GetFromJsonAsync<JsonElement[]>(
                $"/api/public/booking/{slug}/slots?serviceId={s.MachineService}&date={s.Day}&practitionerId={practitioner}"
            )
        )!
            .Select(slot => slot.GetProperty("startsAt").GetDateTimeOffset())
            .Min();
        var phone = "93" + Random.Shared.Next(1000000, 9999999);
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var booking = scope.ServiceProvider.GetRequiredService<PublicBookingApplicationService>();
            var target = await booking.ResolveAsync(slug, default);
            await booking.RequestAsync(
                target,
                new OnlineBookingRequest(
                    s.MachineService,
                    practitioner,
                    opening.ToString("O"),
                    "Pessoa Pendente",
                    phone,
                    null,
                    true
                ),
                Guid.NewGuid().ToString("N"),
                "pending-cleanup-owner",
                default
            );
        }

        var pendingId = (await s.Client.GetFromJsonAsync<JsonElement[]>("/api/online-booking/requests"))!
            .Single(r => r.GetProperty("patientPhone").GetString() == phone)
            .GetProperty("id")
            .GetGuid();
        var activeBooking = await Read(
            await Book(
                s,
                practitioner,
                s.Patients[0],
                s.MachineService,
                opening.AddHours(1).UtcDateTime.ToString("HH:mm")
            )
        );

        using var updated = await UpdateCleanup(s, 15);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);

        await using var connection = new NpgsqlConnection(fixture.Connection);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT "Id", "EndsAt", "EquipmentBusyUntilUtc", "PendingApproval"
            FROM "Appointments"
            WHERE "Id" = ANY(@ids)
            """,
            connection
        );
        command.Parameters.AddWithValue("ids", new[] { pendingId, activeBooking.Id });
        var rows = new Dictionary<Guid, (DateTimeOffset EndsAt, DateTimeOffset? BusyUntil, bool Pending)>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows[reader.GetGuid(0)] = (
                reader.GetFieldValue<DateTimeOffset>(1),
                reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2),
                reader.GetBoolean(3)
            );
        }

        Assert.True(rows[pendingId].Pending);
        Assert.Equal(rows[pendingId].EndsAt, rows[pendingId].BusyUntil);
        Assert.False(rows[activeBooking.Id].Pending);
        Assert.Equal(rows[activeBooking.Id].EndsAt.AddMinutes(15), rows[activeBooking.Id].BusyUntil);
    }

    [PostgresFact]
    public async Task Public_search_honours_published_hours_parallel_use_and_cleanup()
    {
        var day = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7));
        var s = await Seed(day.ToString("yyyy-MM-dd"), cleanupMinutes: 5, machineOnly: true);
        var practitioner = s.Practitioners[0];
        var hours = await Send(
            s.Client,
            HttpMethod.Put,
            $"/api/practitioners/{practitioner}/availability",
            new AvailabilityDefinition(true, [new WeeklyWindow((int)day.DayOfWeek, 9 * 60, 12 * 60)], [], 0)
        );
        Assert.Equal(HttpStatusCode.OK, hours.StatusCode);
        const string slug = "solarios-teste";
        var settings = await Send(
            s.Client,
            HttpMethod.Put,
            "/api/online-booking/settings",
            new SaveOnlineBookingSettings(true, slug, 0, 30, [s.MachineService], null, 0)
        );
        Assert.True(settings.StatusCode == HttpStatusCode.OK, await settings.Content.ReadAsStringAsync());
        var visitor = fixture.Client();

        async Task<DateTimeOffset[]> PublicStarts()
        {
            return (
                await visitor.GetFromJsonAsync<JsonElement[]>(
                    $"/api/public/booking/{slug}/slots?serviceId={s.MachineService}&date={s.Day}&practitionerId={practitioner}"
                )
            )!
                .Select(slot => slot.GetProperty("startsAt").GetDateTimeOffset())
                .ToArray();
        }

        var opening = (await PublicStarts()).Min();
        await Read(
            await Book(
                s,
                practitioner,
                s.Patients[0],
                s.MachineService,
                opening.AddMinutes(10).UtcDateTime.ToString("HH:mm")
            )
        );
        await Read(
            await Book(
                s,
                practitioner,
                s.Patients[1],
                s.PlainService,
                opening.AddMinutes(60).UtcDateTime.ToString("HH:mm")
            )
        );

        var slots = await PublicStarts();
        Assert.DoesNotContain(opening, slots);
        Assert.DoesNotContain(opening.AddMinutes(30), slots);
        Assert.Contains(opening.AddMinutes(45), slots);
        Assert.Contains(opening.AddMinutes(60), slots);
        Assert.All(slots, slot => Assert.InRange(slot, opening, opening.AddHours(3).AddMinutes(-20)));
    }

    [PostgresFact]
    public async Task Online_approval_applies_the_machine_cleanup_configured_after_the_request()
    {
        var day = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(8));
        var s = await Seed(day.ToString("yyyy-MM-dd"), patients: 1, cleanupMinutes: 0, machineOnly: true);
        var practitioner = s.Practitioners[0];
        var hours = await Send(
            s.Client,
            HttpMethod.Put,
            $"/api/practitioners/{practitioner}/availability",
            new AvailabilityDefinition(true, [new WeeklyWindow((int)day.DayOfWeek, 9 * 60, 12 * 60)], [], 0)
        );
        Assert.Equal(HttpStatusCode.OK, hours.StatusCode);
        const string slug = "solarios-aprovacao";
        var current = await s.Client.GetAsync("/api/online-booking/settings");
        var body = await current.Content.ReadAsStringAsync();
        var version =
            current.StatusCode == HttpStatusCode.OK && body.Trim() is { Length: > 0 } text && text != "null"
                ? JsonSerializer.Deserialize<JsonElement>(text).GetProperty("version").GetInt32()
                : 0;
        var settings = await Send(
            s.Client,
            HttpMethod.Put,
            "/api/online-booking/settings",
            new SaveOnlineBookingSettings(true, slug, 0, 30, [s.MachineService], null, version)
        );
        Assert.True(settings.StatusCode == HttpStatusCode.OK, await settings.Content.ReadAsStringAsync());
        var visitor = fixture.Client();
        var opening = (
            await visitor.GetFromJsonAsync<JsonElement[]>(
                $"/api/public/booking/{slug}/slots?serviceId={s.MachineService}&date={s.Day}&practitionerId={practitioner}"
            )
        )!
            .Select(slot => slot.GetProperty("startsAt").GetDateTimeOffset())
            .Min();
        var phone = "93" + Random.Shared.Next(1000000, 9999999);
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var booking = scope.ServiceProvider.GetRequiredService<PublicBookingApplicationService>();
            var target = await booking.ResolveAsync(slug, default);
            await booking.RequestAsync(
                target,
                new OnlineBookingRequest(
                    s.MachineService,
                    practitioner,
                    opening.ToString("O"),
                    "Pessoa Fictícia",
                    phone,
                    null,
                    true
                ),
                Guid.NewGuid().ToString("N"),
                "cleanup-owner",
                default
            );
        }

        // The machine's cleanup changes while the request waits for reception.
        var machine = (await s.Client.GetFromJsonAsync<JsonElement[]>("/api/equipment"))!.Single(x =>
            x.GetProperty("id").GetGuid() == s.Machine
        );
        var updated = await Send(
            s.Client,
            HttpMethod.Put,
            $"/api/equipment/{s.Machine}",
            new
            {
                name = s.MachineName,
                active = true,
                version = machine.GetProperty("version").GetInt32(),
                cleanupMinutes = 10,
            }
        );
        Assert.True(updated.StatusCode == HttpStatusCode.OK, await updated.Content.ReadAsStringAsync());

        var pending = (
            await s.Client.GetFromJsonAsync<JsonElement[]>("/api/online-booking/requests")
        )!.Single(r => r.GetProperty("patientPhone").GetString() == phone);
        var approved = await Send(
            s.Client,
            HttpMethod.Post,
            $"/api/online-booking/requests/{pending.GetProperty("id").GetGuid()}/approve",
            null,
            version: pending.GetProperty("version").GetInt32()
        );
        Assert.True(approved.StatusCode == HttpStatusCode.OK, await approved.Content.ReadAsStringAsync());

        // 20 min session + 10 min cleanup: a session starting 25 min later overlaps the cleanup.
        var inCleanup = await Book(
            s,
            s.Practitioners[1],
            s.Patients[0],
            s.MachineService,
            opening.AddMinutes(25).UtcDateTime.ToString("HH:mm")
        );
        Assert.Equal(HttpStatusCode.Conflict, inCleanup.StatusCode);
        Assert.Contains(Busy, await inCleanup.Content.ReadAsStringAsync());
        await Read(
            await Book(
                s,
                s.Practitioners[1],
                s.Patients[0],
                s.MachineService,
                opening.AddMinutes(30).UtcDateTime.ToString("HH:mm")
            )
        );
    }

    [PostgresFact]
    public async Task Rescheduling_keeps_practitioner_rule_and_respects_updated_machine_cleanup()
    {
        var s = await Seed("2032-03-10", patients: 4, cleanupMinutes: 5, machineOnly: true);
        var practitioner = s.Practitioners[0];
        var mover = await Read(await Book(s, practitioner, s.Patients[0], s.MachineService, "09:00"));
        await Read(await Book(s, practitioner, s.Patients[1], s.MachineService, "10:00"));

        var machine = await Send(
            s.Client,
            HttpMethod.Put,
            $"/api/equipment/{s.Machine}",
            new
            {
                name = s.MachineName,
                active = true,
                version = 1,
                cleanupMinutes = 10,
            }
        );
        Assert.Equal(HttpStatusCode.OK, machine.StatusCode);
        var service = await Send(
            s.Client,
            HttpMethod.Put,
            $"/api/services/{s.MachineService}",
            new
            {
                name = "Solário",
                durationMinutes = 20,
                price = 40,
                version = 1,
                occupiesPractitioner = true,
            }
        );
        Assert.Equal(HttpStatusCode.OK, service.StatusCode);
        await Read(await Book(s, practitioner, s.Patients[2], s.PlainService, "10:25"));

        using var tooEarly = await Send(
            s.Client,
            HttpMethod.Post,
            $"/api/appointments/{mover.Id}/reschedule",
            new { startsAt = At(s.Day, "10:25"), durationMinutes = 20 },
            version: mover.Version
        );
        Assert.Equal(HttpStatusCode.Conflict, tooEarly.StatusCode);
        Assert.Contains(Busy, await tooEarly.Content.ReadAsStringAsync());
        using var moved = await Send(
            s.Client,
            HttpMethod.Post,
            $"/api/appointments/{mover.Id}/reschedule",
            new { startsAt = At(s.Day, "10:30"), durationMinutes = 20 },
            version: mover.Version
        );
        Assert.True(moved.StatusCode == HttpStatusCode.OK, await moved.Content.ReadAsStringAsync());

        var busy = await Book(s, s.Practitioners[1], s.Patients[3], s.MachineService, "10:55");
        Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
        Assert.Contains(Busy, await busy.Content.ReadAsStringAsync());
        await Read(await Book(s, s.Practitioners[1], s.Patients[3], s.MachineService, "11:00"));
    }

    [PostgresFact]
    public async Task Machine_is_shared_by_practitioners_and_never_double_booked()
    {
        var s = await Seed("2032-03-01");
        var first = await Book(s, s.Practitioners[0], s.Patients[0], s.MachineService, "10:00");
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        var clash = await Book(s, s.Practitioners[1], s.Patients[1], s.MachineService, "10:15");
        Assert.Equal(HttpStatusCode.Conflict, clash.StatusCode);
        Assert.Contains(Busy, await clash.Content.ReadAsStringAsync());

        // The same practitioner and hour remain usable for a service without the machine.
        var plain = await Book(s, s.Practitioners[1], s.Patients[1], s.PlainService, "10:15");
        Assert.Equal(HttpStatusCode.Created, plain.StatusCode);

        // Back-to-back use is allowed with the default zero cleanup.
        var next = await Book(s, s.Practitioners[2], s.Patients[2], s.MachineService, "10:30");
        Assert.Equal(HttpStatusCode.Created, next.StatusCode);
    }

    [PostgresFact]
    public async Task Slot_search_offers_only_times_where_practitioner_and_machine_are_both_free()
    {
        var s = await Seed("2032-03-02");
        Assert.Equal(
            HttpStatusCode.Created,
            (await Book(s, s.Practitioners[0], s.Patients[0], s.MachineService, "10:00")).StatusCode
        );
        var machine = await Starts(s, s.Practitioners[1], s.MachineService);
        var plain = await Starts(s, s.Practitioners[1], s.PlainService);

        Assert.DoesNotContain(At(s.Day, "10:00"), machine);
        Assert.DoesNotContain(At(s.Day, "09:45"), machine);
        Assert.Contains(At(s.Day, "10:30"), machine);
        Assert.Contains(At(s.Day, "09:30"), machine);
        Assert.Contains(At(s.Day, "10:00"), plain);
    }

    [PostgresFact]
    public async Task Reschedule_into_an_occupied_machine_is_refused_and_cancelling_frees_it()
    {
        var s = await Seed("2032-03-03");
        var holder = await Read(await Book(s, s.Practitioners[0], s.Patients[0], s.MachineService, "10:00"));
        var mover = await Read(await Book(s, s.Practitioners[1], s.Patients[1], s.MachineService, "12:00"));

        var moved = await Send(
            s.Client,
            HttpMethod.Post,
            $"/api/appointments/{mover.Id}/reschedule",
            new { startsAt = At(s.Day, "10:15"), durationMinutes = 30 },
            version: mover.Version
        );
        Assert.Equal(HttpStatusCode.Conflict, moved.StatusCode);
        Assert.Contains(Busy, await moved.Content.ReadAsStringAsync());

        var cancelled = await Send(
            s.Client,
            HttpMethod.Post,
            $"/api/appointments/{holder.Id}/cancel",
            null,
            version: holder.Version
        );
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        var retried = await Send(
            s.Client,
            HttpMethod.Post,
            $"/api/appointments/{mover.Id}/reschedule",
            new { startsAt = At(s.Day, "10:15"), durationMinutes = 30 },
            version: mover.Version
        );
        Assert.Equal(HttpStatusCode.OK, retried.StatusCode);
    }

    [PostgresFact]
    public async Task Concurrent_bookings_of_one_machine_leave_exactly_one_winner_and_no_server_error()
    {
        var s = await Seed("2032-03-04", 6, 6);
        var responses = await Task.WhenAll(
            Enumerable
                .Range(0, 6)
                .Select(i => Book(s, s.Practitioners[i], s.Patients[i], s.MachineService, "11:00"))
        );
        Assert.Single(responses, x => x.StatusCode == HttpStatusCode.Created);
        Assert.All(
            responses.Where(x => x.StatusCode != HttpStatusCode.Created),
            x => Assert.Equal(HttpStatusCode.Conflict, x.StatusCode)
        );
        Assert.Equal(0, await Overlaps());
    }

    [PostgresFact]
    public async Task Deactivated_machine_blocks_new_use_but_keeps_existing_bookings()
    {
        var s = await Seed("2032-03-05");
        var kept = await Read(await Book(s, s.Practitioners[0], s.Patients[0], s.MachineService, "09:00"));
        var machine = (await s.Client.GetFromJsonAsync<JsonElement>("/api/equipment"))
            .EnumerateArray()
            .Single(x => x.GetProperty("id").GetGuid() == s.Machine);
        var off = await Send(
            s.Client,
            HttpMethod.Put,
            $"/api/equipment/{s.Machine}",
            new
            {
                name = machine.GetProperty("name").GetString(),
                active = false,
                version = machine.GetProperty("version").GetInt32(),
            }
        );
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);

        var refused = await Book(s, s.Practitioners[1], s.Patients[1], s.MachineService, "14:00");
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains(Inactive, await refused.Content.ReadAsStringAsync());
        Assert.Empty(await Starts(s, s.Practitioners[1], s.MachineService));

        var newService = await Send(
            s.Client,
            HttpMethod.Post,
            "/api/services",
            new
            {
                name = "Com máquina desativada",
                durationMinutes = 30,
                price = 10,
                equipmentId = s.Machine,
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, newService.StatusCode);

        var existing = await s.Client.GetFromJsonAsync<JsonElement>($"/api/appointments/{kept.Id}");
        Assert.Equal("Scheduled", existing.GetProperty("appointment").GetProperty("status").GetString());
    }

    [PostgresFact]
    public async Task Machine_names_are_unique_per_clinic_and_updates_need_the_current_version()
    {
        var s = await Seed("2032-03-06");
        var duplicate = await Send(s.Client, HttpMethod.Post, "/api/equipment", new { name = s.MachineName });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        var stale = await Send(
            s.Client,
            HttpMethod.Put,
            $"/api/equipment/{s.Machine}",
            new
            {
                name = "Outro nome",
                active = true,
                version = 99,
            }
        );
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
    }

    [PostgresFact]
    public async Task Saving_a_service_without_the_field_keeps_its_machine_and_null_removes_it()
    {
        var s = await Seed("2032-03-07");

        async Task<JsonElement> Current()
        {
            return (await s.Client.GetFromJsonAsync<JsonElement>("/api/services"))
                .EnumerateArray()
                .Single(x => x.GetProperty("id").GetGuid() == s.MachineService);
        }

        var before = await Current();
        var kept = await Send(
            s.Client,
            HttpMethod.Put,
            $"/api/services/{s.MachineService}",
            new
            {
                name = "Laser renomeado",
                durationMinutes = 30,
                price = 45,
                typeId = (Guid?)null,
                version = before.GetProperty("version").GetInt32(),
            }
        );
        Assert.Equal(HttpStatusCode.OK, kept.StatusCode);
        Assert.Equal(s.Machine, (await Current()).GetProperty("equipmentId").GetGuid());

        var removed = await Send(
            s.Client,
            HttpMethod.Put,
            $"/api/services/{s.MachineService}",
            new
            {
                name = "Laser renomeado",
                durationMinutes = 30,
                price = 45,
                typeId = (Guid?)null,
                version = (await Current()).GetProperty("version").GetInt32(),
                equipmentId = (Guid?)null,
            }
        );
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await Current()).GetProperty("equipmentId").ValueKind);
    }

    private sealed record Setup(
        HttpClient Client,
        string Day,
        Guid Machine,
        string MachineName,
        Guid MachineService,
        Guid PlainService,
        Guid[] Practitioners,
        Guid[] Patients
    );

    private sealed record Booking(Guid Id, int Version);

    private async Task<Setup> Seed(
        string day,
        int practitioners = 3,
        int patients = 3,
        int cleanupMinutes = 0,
        bool machineOnly = false
    )
    {
        var client = fixture.Client();
        var login = await Send(
            client,
            HttpMethod.Post,
            "/api/auth/login",
            new { username = "admin", password = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        var name = "Laser " + Guid.NewGuid().ToString("N")[..6];
        var machine = await Created(
            await Send(client, HttpMethod.Post, "/api/equipment", new { name, cleanupMinutes })
        );
        var machineService = await Created(
            await Send(
                client,
                HttpMethod.Post,
                "/api/services",
                new
                {
                    name = "Depilação laser " + day,
                    durationMinutes = machineOnly ? 20 : 30,
                    occupiesPractitioner = !machineOnly,
                    price = 40,
                    equipmentId = machine,
                }
            )
        );
        var plainService = await Created(
            await Send(
                client,
                HttpMethod.Post,
                "/api/services",
                new
                {
                    name = "Consulta " + day,
                    durationMinutes = 30,
                    price = 20,
                }
            )
        );
        var people = new Guid[practitioners];
        for (var i = 0; i < practitioners; i++)
        {
            people[i] = await FixtureStaffProvisioning.PractitionerAsync(fixture, $"Profissional {day} {i}");
        }

        var clients = new Guid[patients];
        for (var i = 0; i < patients; i++)
        {
            clients[i] = await Created(
                await Send(client, HttpMethod.Post, "/api/patients", new { name = $"Paciente {day} {i}" })
            );
        }

        return new Setup(client, day, machine, name, machineService, plainService, people, clients);
    }

    private static string At(string day, string time)
    {
        return $"{day}T{time}:00+00:00";
    }

    private static async Task<JsonElement> GetMachine(Setup s)
    {
        return (await s.Client.GetFromJsonAsync<JsonElement>("/api/equipment"))
            .EnumerateArray()
            .Single(x => x.GetProperty("id").GetGuid() == s.Machine);
    }

    private static async Task<HttpResponseMessage> UpdateCleanup(Setup s, int cleanupMinutes)
    {
        return await Send(
            s.Client,
            HttpMethod.Put,
            $"/api/equipment/{s.Machine}",
            new
            {
                name = s.MachineName,
                active = true,
                version = (await GetMachine(s)).GetProperty("version").GetInt32(),
                cleanupMinutes,
            }
        );
    }

    private static Task<HttpResponseMessage> Book(
        Setup s,
        Guid practitioner,
        Guid patient,
        Guid service,
        string time
    )
    {
        return Send(
            s.Client,
            HttpMethod.Post,
            "/api/appointments",
            new
            {
                patientId = patient,
                serviceId = service,
                practitionerId = practitioner,
                startsAt = At(s.Day, time),
            },
            Guid.NewGuid().ToString()
        );
    }

    private static async Task<HashSet<string>> Starts(Setup s, Guid practitioner, Guid service)
    {
        var result = await s.Client.GetFromJsonAsync<JsonElement>(
            $"/api/availability/slots?practitionerId={practitioner}&serviceId={service}"
                + $"&from={Uri.EscapeDataString(At(s.Day, "08:00"))}&to={Uri.EscapeDataString(At(s.Day, "18:00"))}&stepMinutes=5"
        );
        return result
            .GetProperty("items")
            .EnumerateArray()
            .Select(x =>
                At(s.Day, x.GetProperty("startsAt").GetDateTimeOffset().ToUniversalTime().ToString("HH:mm"))
            )
            .ToHashSet();
    }

    private async Task<long> Overlaps()
    {
        await using var connection = new NpgsqlConnection(fixture.Connection);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT count(*) FROM "Appointments" a JOIN "Appointments" b ON a."Id" < b."Id"
            WHERE a."EquipmentId" IS NOT NULL AND a."ClinicId" = b."ClinicId" AND a."EquipmentId" = b."EquipmentId"
              AND NOT a."PendingApproval" AND NOT b."PendingApproval"
              AND a."Status" IN ('Scheduled','Confirmed','Completed') AND b."Status" IN ('Scheduled','Confirmed','Completed')
              AND tstzrange(a."StartsAt", a."EndsAt", '[)') && tstzrange(b."StartsAt", b."EndsAt", '[)')
            """,
            connection
        );
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<Booking> Read(HttpResponseMessage response)
    {
        Assert.True(
            response.StatusCode == HttpStatusCode.Created,
            await response.Content.ReadAsStringAsync()
        );
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return new Booking(body.GetProperty("id").GetGuid(), body.GetProperty("version").GetInt32());
    }

    private static async Task<Guid> Created(HttpResponseMessage response)
    {
        Assert.True(
            response.StatusCode == HttpStatusCode.Created,
            await response.Content.ReadAsStringAsync()
        );
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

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
        {
            request.Headers.Add("Idempotency-Key", key);
        }

        if (version is not null)
        {
            request.Headers.Add("If-Match", $"\"{version}\"");
        }

        return await client.SendAsync(request);
    }
}
