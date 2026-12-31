using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Repositories;
using GabineteFlow.Scheduling.Availability;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

// Option B: InMaintenance blocks new bookings and public slots while existing appointments
// stay untouched; the utilization report feeds the admin warning counts.
public sealed class EquipmentUtilizationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string Maintenance =
        "Este equipamento encontra-se em manutenção e não aceita novas marcações.";

    [PostgresFact]
    public async Task Maintenance_blocks_new_bookings_and_slots_but_keeps_existing_appointments()
    {
        var s = await Seed();
        var kept = await Read(await Book(s, s.MachineService, "2032-04-06T10:00:00+00:00"));
        var day = NextMonday();
        await SetAvailability(s.Practitioner, (int)day.DayOfWeek, 9 * 60, 12 * 60);
        var slug = await EnableOnlineBooking(s);

        Assert.True(await PublicSlotCount(slug, s.MachineService, day) > 0);

        var on = await Update(s, true);
        Assert.Equal(HttpStatusCode.OK, on.StatusCode);
        Assert.True(
            (await on.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("inMaintenance").GetBoolean()
        );

        var refused = await Book(s, s.MachineService, "2032-04-06T11:00:00+00:00");
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains(Maintenance, await refused.Content.ReadAsStringAsync());

        var slotDay = day.ToString("yyyy-MM-dd");
        Assert.Empty(await InternalSlots(s, s.MachineService, slotDay));
        Assert.NotEmpty(await InternalSlots(s, s.PlainService, slotDay));
        Assert.Equal(0, await PublicSlotCount(slug, s.MachineService, day));

        var existing = await s.Client.GetFromJsonAsync<JsonElement>($"/api/appointments/{kept.Id}");
        Assert.Equal("Scheduled", existing.GetProperty("appointment").GetProperty("status").GetString());

        var utilization = await Utilization(s.Client, "7d");
        var item = Item(utilization, s.Machine);
        Assert.True(item.GetProperty("inMaintenance").GetBoolean());
        Assert.True(item.GetProperty("futureScheduledCount").GetInt32() >= 1);
        Assert.Equal(
            kept.Start,
            DateTimeOffset.Parse(item.GetProperty("nextAppointmentStartsAtUtc").GetString()!)
        );
    }

    [PostgresFact]
    public async Task Inactive_equipment_cannot_stay_in_maintenance()
    {
        var s = await Seed();
        var on = await Update(s, true);
        Assert.Equal(HttpStatusCode.OK, on.StatusCode);
        var machine = await on.Content.ReadFromJsonAsync<JsonElement>();
        var off = await Send(
            s.Client,
            HttpMethod.Put,
            $"/api/equipment/{s.Machine}",
            new
            {
                name = machine.GetProperty("name").GetString(),
                active = false,
                version = machine.GetProperty("version").GetInt32(),
                inMaintenance = true,
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, off.StatusCode);
    }

    [PostgresFact]
    public async Task Utilization_counts_sessions_hours_future_and_isolates_clinics()
    {
        var s = await Seed();
        var yesterday = Yesterday();
        var windowDay = (int)DateOnly.Parse(yesterday).DayOfWeek;
        // One enforced 10-hour window on that weekday; a second practitioner with the same
        // window must not double the available hours.
        await SetAvailability(s.Practitioner, windowDay, 8 * 60, 18 * 60);
        await SetAvailability(await ExtraPractitioner(), windowDay, 8 * 60, 18 * 60);

        var completed = await Body(await Book(s, s.MachineService, $"{yesterday}T10:00:00+00:00"));
        var completedId = completed.GetProperty("id").GetGuid();
        var version = completed.GetProperty("version").GetInt32();
        Assert.Equal(
            HttpStatusCode.OK,
            (
                await Send(
                    s.Client,
                    HttpMethod.Post,
                    $"/api/appointments/{completedId}/complete",
                    null,
                    version: version
                )
            ).StatusCode
        );
        await Book(s, s.MachineService, $"{yesterday}T11:00:00+00:00"); // stays Scheduled
        var confirmed = await Body(await Book(s, s.MachineService, $"{yesterday}T12:00:00+00:00"));
        var confirmedId = confirmed.GetProperty("id").GetGuid();
        version = confirmed.GetProperty("version").GetInt32();
        Assert.Equal(
            HttpStatusCode.OK,
            (
                await Send(
                    s.Client,
                    HttpMethod.Post,
                    $"/api/appointments/{confirmedId}/confirm",
                    null,
                    version: version
                )
            ).StatusCode
        );
        var cancelled = await Body(await Book(s, s.MachineService, $"{yesterday}T13:00:00+00:00"));
        var cancelledId = cancelled.GetProperty("id").GetGuid();
        version = cancelled.GetProperty("version").GetInt32();
        await Send(
            s.Client,
            HttpMethod.Post,
            $"/api/appointments/{cancelledId}/cancel",
            null,
            version: version
        );
        var noShow = await Body(await Book(s, s.MachineService, $"{yesterday}T14:00:00+00:00"));
        var noShowId = noShow.GetProperty("id").GetGuid();
        version = noShow.GetProperty("version").GetInt32();
        await Send(
            s.Client,
            HttpMethod.Post,
            $"/api/appointments/{noShowId}/no-show",
            null,
            version: version
        );
        var futureBody = await Body(await Book(s, s.MachineService, "2032-05-10T09:00:00+00:00"));
        var futureStart = DateTimeOffset.Parse(futureBody.GetProperty("startsAt").GetString()!);

        // A second clinic with its own machine must never leak into this report.
        await SeedForeignEquipment();

        foreach (var period in new[] { "7d", "30d", "month" })
        {
            var report = await Utilization(s.Client, period);
            Assert.DoesNotContain(
                report.GetProperty("items").EnumerateArray(),
                x => x.GetProperty("name").GetString() == "Máquina estrangeira"
            );
            var item = Item(report, s.Machine);
            var (start, end) = PeriodBounds(report);
            var counted = new[]
            {
                ($"{yesterday}T10:00:00+00:00", "Completed"),
                ($"{yesterday}T11:00:00+00:00", "Scheduled"),
                ($"{yesterday}T12:00:00+00:00", "Confirmed"),
            }
                .Where(x =>
                {
                    var at = DateTimeOffset.Parse(x.Item1);
                    return at >= start && at < end;
                })
                .ToList();
            Assert.Equal(counted.Count, item.GetProperty("scheduledSessions").GetInt32());
            Assert.Equal(
                counted.Count(x => x.Item2 == "Completed"),
                item.GetProperty("completedSessions").GetInt32()
            );
            Assert.Equal(
                Math.Round(counted.Count * 30 / 60.0, 1),
                item.GetProperty("bookedHours").GetDouble(),
                3
            );

            var from = DateOnly.Parse(report.GetProperty("fromDate").GetString()!);
            var to = DateOnly.Parse(report.GetProperty("toDate").GetString()!);
            var expectedMinutes = 0.0;
            for (var d = from; d <= to; d = d.AddDays(1))
            {
                if ((int)d.DayOfWeek == windowDay)
                {
                    expectedMinutes += 600;
                }
            }

            Assert.Equal(
                Math.Round(expectedMinutes / 60.0, 1),
                item.GetProperty("availableHours").GetDouble(),
                3
            );
            if (expectedMinutes <= 0)
            {
                Assert.Equal(JsonValueKind.Null, item.GetProperty("utilizationPercent").ValueKind);
            }
            else
            {
                Assert.Equal(
                    Math.Round(counted.Count * 30.0 / expectedMinutes * 100.0, 1),
                    item.GetProperty("utilizationPercent").GetDouble(),
                    3
                );
            }

            Assert.Equal(1, item.GetProperty("futureScheduledCount").GetInt32());
            Assert.Equal(
                futureStart,
                DateTimeOffset.Parse(item.GetProperty("nextAppointmentStartsAtUtc").GetString()!)
            );
        }
    }

    [PostgresFact]
    public async Task Weekly_window_spanning_the_dst_gap_does_not_break_the_report()
    {
        var s = await Seed();
        // Sunday 01:00–02:30 Europe/Lisbon: on 2026-03-29 the clock jumps 01:00→02:00, so the
        // window start is a nonexistent local time that must not reach ConvertTimeToUtc raw.
        await SetAvailability(s.Practitioner, 0, 60, 150);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var report = await new EquipmentUtilizationService(
            new EquipmentRepository(services.GetRequiredService<ApplicationDbContext>(), TimeProvider.System),
            services.GetRequiredService<IClinicRepository>(),
            new FixedClock(new DateTimeOffset(2026, 3, 30, 12, 0, 0, TimeSpan.Zero))
        ).GetAsync(fixture.ClinicId, "30d", default);
        var item = report.Items.Single(x => x.Id == s.Machine);
        // 2026-03-01..2026-03-30 holds five Sundays: four full 90-minute windows plus the
        // spring-forward Sunday, which only contributes its valid 30 minutes (02:00–02:30).
        Assert.Equal(6.5, item.AvailableHours);
    }

    [PostgresFact]
    public async Task Pending_online_requests_do_not_inflate_utilization_or_next_appointment()
    {
        var s = await Seed();
        var day = NextMonday();
        await SetAvailability(s.Practitioner, (int)day.DayOfWeek, 9 * 60, 12 * 60);
        var slug = await EnableOnlineBooking(s);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var booking = scope.ServiceProvider.GetRequiredService<PublicBookingApplicationService>();
        var target = await booking.ResolveAsync(slug, default);
        var slot = (
            await booking.GetSlotsAsync(
                slug,
                s.MachineService,
                s.Practitioner,
                day.ToString("yyyy-MM-dd"),
                default
            )
        ).MinBy(x => x.StartsAt)!;
        var phone = "91" + Random.Shared.Next(1000000, 9999999);
        await booking.RequestAsync(
            target,
            new OnlineBookingRequest(
                s.MachineService,
                s.Practitioner,
                slot.StartsAt.ToString("O"),
                "Paciente Pendente",
                phone,
                null,
                true
            ),
            Guid.NewGuid().ToString("N"),
            "pending-owner",
            default
        );

        var item = Item(await Utilization(s.Client, "30d"), s.Machine);
        Assert.Equal(0, item.GetProperty("scheduledSessions").GetInt32());
        Assert.Equal(0, item.GetProperty("futureScheduledCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, item.GetProperty("nextAppointmentStartsAtUtc").ValueKind);
    }

    [PostgresFact]
    public async Task Maintenance_also_blocks_reschedule_online_approval_and_waitlist_booking()
    {
        var s = await Seed();
        var day = NextMonday();
        await SetAvailability(s.Practitioner, (int)day.DayOfWeek, 9 * 60, 12 * 60);
        var slug = await EnableOnlineBooking(s);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var booking = scope.ServiceProvider.GetRequiredService<PublicBookingApplicationService>();
        var target = await booking.ResolveAsync(slug, default);

        // Kept booking for the reschedule attempt; the waitlist vacancy is a cancelled booking.
        var kept = await Read(await Book(s, s.MachineService, "2032-04-06T10:00:00+00:00"));
        var vacancyStart = new DateTimeOffset(DateTime.UtcNow.AddDays(10).Date.AddHours(10), TimeSpan.Zero);
        var vacancyBody = await Body(await Book(s, s.MachineService, vacancyStart.ToString("O")));
        var vacancyId = vacancyBody.GetProperty("id").GetGuid();
        var vacancyVersion = vacancyBody.GetProperty("version").GetInt32();
        Assert.Equal(
            HttpStatusCode.OK,
            (
                await Send(
                    s.Client,
                    HttpMethod.Post,
                    $"/api/appointments/{vacancyId}/cancel",
                    null,
                    version: vacancyVersion
                )
            ).StatusCode
        );

        // Pending online request created while the machine is bookable; approval re-checks maintenance.
        var slot = (
            await booking.GetSlotsAsync(
                slug,
                s.MachineService,
                s.Practitioner,
                day.ToString("yyyy-MM-dd"),
                default
            )
        ).MinBy(x => x.StartsAt)!;
        var phone = "92" + Random.Shared.Next(1000000, 9999999);
        await booking.RequestAsync(
            target,
            new OnlineBookingRequest(
                s.MachineService,
                s.Practitioner,
                slot.StartsAt.ToString("O"),
                "Paciente Pendente",
                phone,
                null,
                true
            ),
            Guid.NewGuid().ToString("N"),
            "pending-owner",
            default
        );
        var pending = (
            await s.Client.GetFromJsonAsync<JsonElement[]>("/api/online-booking/requests")
        )!.Single(r => r.GetProperty("patientPhone").GetString() == phone);
        var approveUrl = $"/api/online-booking/requests/{pending.GetProperty("id").GetGuid()}/approve";
        var approveVersion = pending.GetProperty("version").GetInt32();

        // Waitlist entry matched to the vacancy while the machine is bookable.
        using var added = await Send(
            s.Client,
            HttpMethod.Post,
            "/api/smart-scheduling/waitlist",
            new
            {
                patientId = s.Patient,
                serviceId = s.MachineService,
                preferredPractitionerId = s.Practitioner,
                earliestStart = vacancyStart.AddHours(-1).ToString("O"),
                latestEnd = vacancyStart.AddHours(3).ToString("O"),
            }
        );
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        var entry = (await added.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var suggestion = Assert.Single(
            await s.Client.GetFromJsonAsync<JsonElement[]>(
                $"/api/smart-scheduling/vacancies/{vacancyId}/suggestions"
            ) ?? []
        );
        var equipmentId = suggestion.GetProperty("equipmentId");
        var approval = new
        {
            vacancyId,
            version = suggestion.GetProperty("version").GetInt32(),
            startsAt = suggestion.GetProperty("startsAt").GetString(),
            endsAt = suggestion.GetProperty("endsAt").GetString(),
            serviceId = suggestion.GetProperty("serviceId").GetGuid(),
            practitionerId = suggestion.GetProperty("practitionerId").GetGuid(),
            equipmentId = equipmentId.ValueKind == JsonValueKind.Null ? (Guid?)null : equipmentId.GetGuid(),
        };

        Assert.Equal(HttpStatusCode.OK, (await Update(s, true)).StatusCode);

        var reschedule = await Send(
            s.Client,
            HttpMethod.Post,
            $"/api/appointments/{kept.Id}/reschedule",
            new { startsAt = kept.Start.AddDays(1).ToString("O"), durationMinutes = 30 },
            Guid.NewGuid().ToString(),
            kept.Version
        );
        Assert.Equal(HttpStatusCode.Conflict, reschedule.StatusCode);
        Assert.Contains("manutenção", await reschedule.Content.ReadAsStringAsync());

        var approveOnline = await Send(s.Client, HttpMethod.Post, approveUrl, null, version: approveVersion);
        Assert.Equal(HttpStatusCode.Conflict, approveOnline.StatusCode);
        Assert.Contains("manutenção", await approveOnline.Content.ReadAsStringAsync());

        using var suggestions = await s.Client.GetAsync(
            $"/api/smart-scheduling/vacancies/{vacancyId}/suggestions"
        );
        Assert.Equal(HttpStatusCode.Conflict, suggestions.StatusCode);
        var approveWaitlist = await Send(
            s.Client,
            HttpMethod.Post,
            $"/api/smart-scheduling/waitlist/{entry}/approve",
            approval
        );
        Assert.Equal(HttpStatusCode.Conflict, approveWaitlist.StatusCode);
    }

    [PostgresFact]
    public async Task PatientPortalEquipment_uses_published_equipment_and_elapsed_availability_only()
    {
        var s = await Seed(true);
        using var staff = s.Client;
        var now = new DateTimeOffset(2026, 11, 22, 12, 0, 0, TimeSpan.Zero);
        await SetAvailability(s.Practitioner, (int)now.DayOfWeek, 8 * 60, 18 * 60);
        await Body(await Book(s, s.MachineService, now.AddHours(-2).ToString("O")));
        await Body(await Book(s, s.MachineService, now.AddHours(2).ToString("O")));
        var slug = await EnableOnlineBooking(s);

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var booking = services.GetRequiredService<PublicBookingApplicationService>();
        var target = await booking.ResolvePublicAccessAsync(slug, default);
        var clock = new FixedClock(now);
        var portal = new PatientPortalEquipmentService(
            services.GetRequiredService<IOnlineBookingRepository>(),
            services.GetRequiredService<IOnlineBookingRepository>(),
            new EquipmentUtilizationService(
                services.GetRequiredService<IEquipmentRepository>(),
                services.GetRequiredService<IClinicRepository>(),
                clock
            ),
            clock
        );
        var result = await portal.ListAsync(target, "portal-owner", "pessoa@example.invalid", default);
        var item = Assert.Single(result.Items);
        Assert.Equal(s.Machine, item.Id);
        Assert.Equal(12.5m, item.UtilizationPercent);
        Assert.Equal("low", item.DemandLevel);
        Assert.Equal(s.MachineService, Assert.Single(item.Services).Id);

        using var anonymous = fixture.Client();
        using var publicPage = await anonymous.GetAsync($"/api/public/booking/{slug}");
        Assert.Equal(HttpStatusCode.OK, publicPage.StatusCode);
        var json = await publicPage.Content.ReadAsStringAsync();
        Assert.Contains(s.Machine.ToString(), json);
        Assert.DoesNotContain("utilizationPercent", json);
        Assert.DoesNotContain("demandLevel", json);
    }

    [PostgresFact]
    public async Task Utilization_without_schedules_reports_zero_availability_and_rejects_bad_input()
    {
        var s = await Seed();
        // Seed clears availability windows, so this scenario really has no configured schedule.
        var report = await Utilization(s.Client, "30d");
        var item = Item(report, s.Machine);
        Assert.Equal(0.0, item.GetProperty("availableHours").GetDouble());
        Assert.Equal(JsonValueKind.Null, item.GetProperty("utilizationPercent").ValueKind);
        Assert.Equal("30d", report.GetProperty("period").GetString());

        var invalid = await s.Client.GetAsync("/api/equipment/utilization?period=1y");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        // A supplied blank period is invalid input; only an omitted parameter selects the default.
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await s.Client.GetAsync("/api/equipment/utilization?period=")).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await s.Client.GetAsync("/api/equipment/utilization?period=%20")).StatusCode
        );

        using var reception = await Login("reception");
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await reception.GetAsync("/api/equipment/utilization")).StatusCode
        );

        using var staff = await Login(await PractitionerUsername(await ExtraPractitioner()));
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await staff.GetAsync("/api/equipment/utilization")).StatusCode
        );
    }

    [PostgresFact]
    public async Task Utilization_aggregates_in_sql_and_portal_never_queries_future_appointments()
    {
        var s = await Seed(true);
        var idle = await Created(
            await Send(
                s.Client,
                HttpMethod.Post,
                "/api/equipment",
                new { name = "Parada " + Guid.NewGuid().ToString("N")[..6], published = true }
            )
        );

        // The period is yesterday (UTC): the completed booking must already have started for
        // /complete to accept it, and the clipped booking ends just after periodEnd.
        var yesterday = DateOnly.Parse(Yesterday());
        var periodStart = new DateTimeOffset(yesterday.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var periodEnd = periodStart.AddDays(1);
        var nowUtc = periodEnd;

        var completed = await Read(await Book(s, s.MachineService, $"{yesterday:yyyy-MM-dd}T10:00:00+00:00"));
        Assert.Equal(
            HttpStatusCode.OK,
            (
                await Send(
                    s.Client,
                    HttpMethod.Post,
                    $"/api/appointments/{completed.Id}/complete",
                    null,
                    version: completed.Version
                )
            ).StatusCode
        );
        await Book(s, s.MachineService, $"{yesterday:yyyy-MM-dd}T11:00:00+00:00");
        // Ends 20 minutes after periodEnd: staff reports count all 30, the portal clips to 10.
        await Book(s, s.MachineService, $"{yesterday:yyyy-MM-dd}T23:50:00+00:00");
        var futureStart = new DateTimeOffset(DateTime.UtcNow.AddDays(1).Date.AddHours(9), TimeSpan.Zero);
        await Book(s, s.MachineService, futureStart.ToString("O"));

        var sql = new RecordingInterceptor();
        await using var db = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(fixture.Connection)
                .AddInterceptors(sql)
                .Options
        );
        var repository = new EquipmentRepository(db, TimeProvider.System);

        var staff = await repository.GetUtilizationAsync(
            fixture.ClinicId,
            yesterday,
            yesterday,
            periodStart,
            periodEnd,
            nowUtc,
            null,
            default
        );
        var machine = staff.Single(x => x.Id == s.Machine);
        Assert.Equal(3, machine.ScheduledSessions);
        Assert.Equal(1, machine.CompletedSessions);
        Assert.Equal(1.5, machine.BookedHours);
        Assert.Equal(1, machine.FutureScheduledCount);
        Assert.Equal(futureStart, machine.NextAppointmentStartsAtUtc);
        var idleStaff = staff.Single(x => x.Id == idle);
        Assert.Equal(0, idleStaff.ScheduledSessions);
        Assert.Equal(0, idleStaff.CompletedSessions);
        Assert.Equal(0.0, idleStaff.BookedHours);
        Assert.Equal(0, idleStaff.FutureScheduledCount);
        Assert.Null(idleStaff.NextAppointmentStartsAtUtc);

        var appointmentSql = sql.AppointmentCommands.ToList();
        Assert.Equal(2, appointmentSql.Count);
        Assert.All(
            appointmentSql,
            command => Assert.Contains("group by", command, StringComparison.OrdinalIgnoreCase)
        );
        Assert.Single(
            appointmentSql,
            command => command.Contains("sum(", StringComparison.OrdinalIgnoreCase)
        );
        Assert.Single(
            appointmentSql,
            command => command.Contains("min(", StringComparison.OrdinalIgnoreCase)
        );

        sql.Commands.Clear();
        var portal = await repository.GetUtilizationAsync(
            fixture.ClinicId,
            yesterday,
            yesterday,
            periodStart,
            periodEnd,
            nowUtc,
            [s.Machine, idle],
            default
        );
        var portalMachine = portal.Single(x => x.Id == s.Machine);
        Assert.Equal(3, portalMachine.ScheduledSessions);
        Assert.Equal(1, portalMachine.CompletedSessions);
        Assert.Equal(1.2, portalMachine.BookedHours, 3);
        Assert.Equal(0, portalMachine.FutureScheduledCount);
        Assert.Null(portalMachine.NextAppointmentStartsAtUtc);
        Assert.All(portal, x => Assert.Equal(0, x.FutureScheduledCount));

        var portalSql = sql.AppointmentCommands.ToList();
        Assert.Single(portalSql);
        Assert.Contains("group by", portalSql[0], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sum(", portalSql[0], StringComparison.OrdinalIgnoreCase);
    }

    private sealed class RecordingInterceptor : DbCommandInterceptor
    {
        public List<string> Commands { get; } = [];

        public IReadOnlyList<string> AppointmentCommands =>
            Commands.Where(command => command.Contains("\"Appointments\"")).ToList();

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default
        )
        {
            Commands.Add(command.CommandText);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed record Setup(
        HttpClient Client,
        Guid Machine,
        Guid MachineService,
        Guid PlainService,
        Guid Practitioner,
        Guid Patient
    );

    private sealed record Booking(Guid Id, int Version, DateTimeOffset Start);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()
        {
            return now;
        }
    }

    private async Task<Setup> Seed(bool published = false)
    {
        // Tests share the fixture clinic and run in any order: start each scenario without
        // availability windows left behind by the previous one.
        await ClearAvailability();
        var client = await Login("admin");
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var machine = await Created(
            await Send(client, HttpMethod.Post, "/api/equipment", new { name = "Laser " + suffix, published })
        );
        var machineService = await Created(
            await Send(
                client,
                HttpMethod.Post,
                "/api/services",
                new
                {
                    name = "Depilação " + suffix,
                    durationMinutes = 30,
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
                    name = "Consulta " + suffix,
                    durationMinutes = 30,
                    price = 20,
                }
            )
        );
        var practitioner = await FixtureStaffProvisioning.PractitionerAsync(fixture, "Utilização " + suffix);
        var patient = await Created(
            await Send(client, HttpMethod.Post, "/api/patients", new { name = "Paciente " + suffix })
        );
        return new Setup(client, machine, machineService, plainService, practitioner, patient);
    }

    private static async Task<string> EnableOnlineBooking(Setup s)
    {
        var slug = "util-" + Guid.NewGuid().ToString("N")[..8];
        var saved = await Send(
            s.Client,
            HttpMethod.Put,
            "/api/online-booking/settings",
            new SaveOnlineBookingSettings(
                true,
                slug,
                0,
                180,
                [s.MachineService, s.PlainService],
                "Bem-vindo",
                await SettingsVersion(s.Client)
            )
        );
        Assert.True(saved.StatusCode == HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        return slug;
    }

    private async Task ClearAvailability()
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.PractitionerAvailability.Where(x => x.ClinicId == fixture.ClinicId).ExecuteDeleteAsync();
    }

    private async Task SetAvailability(Guid practitioner, int dayOfWeek, int startMinute, int endMinute)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.PractitionerAvailability.Add(
            new PractitionerAvailability(
                fixture.ClinicId,
                practitioner,
                "Europe/Lisbon",
                new AvailabilityDefinition(true, [new WeeklyWindow(dayOfWeek, startMinute, endMinute)], [], 0)
            )
        );
        await db.SaveChangesAsync();
    }

    private async Task<Guid> ExtraPractitioner()
    {
        return await FixtureStaffProvisioning.PractitionerAsync(
            fixture,
            "Extra " + Guid.NewGuid().ToString("N")[..6]
        );
    }

    private async Task<string> PractitionerUsername(Guid practitioner)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var staffId = await db
            .PractitionerStaffLinks.Where(x =>
                x.ClinicId == fixture.ClinicId && x.PractitionerId == practitioner
            )
            .Select(x => x.StaffMemberId)
            .SingleAsync();
        var staff = await db.StaffMembers.SingleAsync(x => x.Id == staffId);
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        return (await users.FindByIdAsync(staff.UserId))!.UserName!;
    }

    private async Task SeedForeignEquipment()
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var organization = await db
            .ClinicOrganizations.Where(x => x.ClinicId == fixture.ClinicId)
            .Select(x => x.OrganizationId)
            .SingleAsync();
        var foreign = new Clinic(Guid.NewGuid(), "Gabinete utilization B");
        db.AddRange(foreign, new ClinicOrganization(foreign.Id, organization));
        db.Equipment.Add(new Equipment(foreign.Id, "Máquina estrangeira"));
        await db.SaveChangesAsync();
    }

    private static DateOnly NextMonday()
    {
        var day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7);
        while (day.DayOfWeek != DayOfWeek.Monday)
        {
            day = day.AddDays(1);
        }

        return day;
    }

    private static string Yesterday()
    {
        return DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1).ToString("yyyy-MM-dd");
    }

    private static (DateTimeOffset Start, DateTimeOffset End) PeriodBounds(JsonElement report)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(report.GetProperty("timeZone").GetString()!);

        DateTimeOffset Bound(string date)
        {
            return new DateTimeOffset(
                TimeZoneInfo.ConvertTimeToUtc(DateOnly.Parse(date).ToDateTime(TimeOnly.MinValue), zone),
                TimeSpan.Zero
            );
        }

        return (
            Bound(report.GetProperty("fromDate").GetString()!),
            Bound(report.GetProperty("toDate").GetString()!).AddDays(1)
        );
    }

    private static JsonElement Item(JsonElement report, Guid equipment)
    {
        return report
            .GetProperty("items")
            .EnumerateArray()
            .Single(x => x.GetProperty("id").GetGuid() == equipment);
    }

    private static async Task<JsonElement> Utilization(HttpClient client, string period)
    {
        return await client.GetFromJsonAsync<JsonElement>($"/api/equipment/utilization?period={period}");
    }

    private static async Task<HttpResponseMessage> Update(Setup s, bool inMaintenance)
    {
        var machine = (await s.Client.GetFromJsonAsync<JsonElement>("/api/equipment"))
            .EnumerateArray()
            .Single(x => x.GetProperty("id").GetGuid() == s.Machine);
        return await Send(
            s.Client,
            HttpMethod.Put,
            $"/api/equipment/{s.Machine}",
            new
            {
                name = machine.GetProperty("name").GetString(),
                active = true,
                version = machine.GetProperty("version").GetInt32(),
                inMaintenance,
            }
        );
    }

    private async Task<int> PublicSlotCount(string slug, Guid service, DateOnly day)
    {
        var response = await fixture
            .Client()
            .GetAsync($"/api/public/booking/{slug}/slots?serviceId={service}&date={day:yyyy-MM-dd}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var slots = await response.Content.ReadFromJsonAsync<JsonElement>();
        return slots.GetArrayLength();
    }

    private static async Task<List<string>> InternalSlots(Setup s, Guid service, string day)
    {
        var result = await s.Client.GetFromJsonAsync<JsonElement>(
            $"/api/availability/slots?practitionerId={s.Practitioner}&serviceId={service}"
                + $"&from={Uri.EscapeDataString($"{day}T00:00:00+00:00")}&to={Uri.EscapeDataString($"{day}T23:59:00+00:00")}"
        );
        return result
            .GetProperty("items")
            .EnumerateArray()
            .Select(x => x.GetProperty("startsAt").GetString()!)
            .ToList();
    }

    private static Task<HttpResponseMessage> Book(Setup s, Guid service, string startsAt)
    {
        return Send(
            s.Client,
            HttpMethod.Post,
            "/api/appointments",
            new
            {
                patientId = s.Patient,
                serviceId = service,
                practitionerId = s.Practitioner,
                startsAt,
            },
            Guid.NewGuid().ToString()
        );
    }

    private static async Task<JsonElement> Body(HttpResponseMessage response)
    {
        Assert.True(
            response.StatusCode == HttpStatusCode.Created,
            await response.Content.ReadAsStringAsync()
        );
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<Booking> Read(HttpResponseMessage response)
    {
        Assert.True(
            response.StatusCode == HttpStatusCode.Created,
            await response.Content.ReadAsStringAsync()
        );
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return new Booking(
            body.GetProperty("id").GetGuid(),
            body.GetProperty("version").GetInt32(),
            body.GetProperty("startsAt").GetDateTimeOffset()
        );
    }

    private static async Task<Guid> Created(HttpResponseMessage response)
    {
        Assert.True(
            response.StatusCode == HttpStatusCode.Created,
            await response.Content.ReadAsStringAsync()
        );
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private async Task<HttpClient> Login(string username)
    {
        var client = fixture.Client();
        var login = await Send(
            client,
            HttpMethod.Post,
            "/api/auth/login",
            new { username, password = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        return client;
    }

    private static async Task<int> SettingsVersion(HttpClient client)
    {
        var response = await client.GetAsync("/api/online-booking/settings");
        return response.StatusCode == HttpStatusCode.NoContent
            ? 0
            : (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetInt32();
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
