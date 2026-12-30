using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Api.Team;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using GabineteFlow.Scheduling.Availability;
using GabineteFlow.Scheduling.SmartScheduling;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace GabineteFlow.Api.Integration.Tests;

public sealed partial class TeamAndOwnAgendaTests : IAsyncLifetime
{
    private readonly PostgresFixture fixture = new();

    public Task InitializeAsync()
    {
        return fixture.InitializeAsync();
    }

    public Task DisposeAsync()
    {
        return fixture.DisposeAsync();
    }

    [PostgresFact]
    public async Task Employee_can_finish_own_paid_consultation_early_and_rebook_the_released_time()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var person = await Employee(world, leader);
        var colleague = await Employee(world, leader);
        using var employee = await Login(world, person.Username);
        using var other = await Login(world, colleague.Username);
        var resources = await Resources(world.Clinic);
        var start = DateTimeOffset.UtcNow.AddMinutes(-15);
        using var created = await Send(
            leader,
            HttpMethod.Post,
            "/api/appointments",
            new
            {
                patientId = resources.Patient,
                serviceId = resources.Service,
                practitionerId = person.Practitioner,
                startsAt = start.ToString("O"),
                durationMinutes = 120,
            },
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var paid = await Send(
            leader,
            HttpMethod.Post,
            "/api/cash-register/movements",
            new
            {
                appointmentId = id,
                patientId = resources.Patient,
                type = "Income",
                method = "Cash",
                amount = 35,
                description = "Recebimento da consulta",
            }
        );
        Assert.Equal(HttpStatusCode.Created, paid.StatusCode);
        var receiptId = (await paid.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var next = DateTimeOffset.UtcNow.AddMinutes(5);
        var nextBooking = Booking(resources, person.Practitioner, next.ToString("O"));
        var slotsPath =
            $"/api/availability/slots?practitionerId={person.Practitioner}"
            + $"&serviceId={resources.Service}&from={Uri.EscapeDataString(next.ToString("O"))}"
            + $"&to={Uri.EscapeDataString(next.AddMinutes(45).ToString("O"))}";
        var beforeSlots = await employee.GetFromJsonAsync<JsonElement>(slotsPath);
        Assert.Empty(beforeSlots.GetProperty("items").EnumerateArray());
        using var blocked = await Send(
            leader,
            HttpMethod.Post,
            "/api/appointments",
            nextBooking,
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        using var forbidden = await Send(
            other,
            HttpMethod.Post,
            $"/api/appointments/{id}/complete",
            version: 1
        );
        Assert.Equal(HttpStatusCode.NotFound, forbidden.StatusCode);

        var before = DateTimeOffset.UtcNow;
        using var completed = await Send(
            employee,
            HttpMethod.Post,
            $"/api/appointments/{id}/complete",
            // Paying the consultation bumped the version.
            version: 2
        );
        var after = DateTimeOffset.UtcNow;
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        Assert.Equal("\"3\"", completed.Headers.ETag?.Tag);
        var result = await completed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Completed", result.GetProperty("status").GetString());
        Assert.InRange(result.GetProperty("endsAt").GetDateTimeOffset(), before, after);
        Assert.True(result.GetProperty("paymentRecorded").GetBoolean());
        Assert.False(result.TryGetProperty("expectedPrice", out _));
        Assert.False(result.TryGetProperty("administrativeNotes", out _));
        var afterSlots = await employee.GetFromJsonAsync<JsonElement>(slotsPath);
        Assert.Single(afterSlots.GetProperty("items").EnumerateArray());

        using var stale = await Send(
            employee,
            HttpMethod.Post,
            $"/api/appointments/{id}/complete",
            version: 2
        );
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        using var repeated = await Send(
            employee,
            HttpMethod.Post,
            $"/api/appointments/{id}/complete",
            version: 3
        );
        Assert.Equal(HttpStatusCode.BadRequest, repeated.StatusCode);
        using var rebooked = await Send(
            leader,
            HttpMethod.Post,
            "/api/appointments",
            nextBooking,
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.Created, rebooked.StatusCode);
        var futureId = (await rebooked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var future = await Send(
            employee,
            HttpMethod.Post,
            $"/api/appointments/{futureId}/complete",
            version: 1
        );
        Assert.Equal(HttpStatusCode.BadRequest, future.StatusCode);
        var details = await leader.GetFromJsonAsync<JsonElement>($"/api/appointments/{id}");
        Assert.Equal(35m, details.GetProperty("appointment").GetProperty("expectedPrice").GetDecimal());
        Assert.Equal(receiptId, details.GetProperty("payment").GetProperty("id").GetGuid());
        Assert.Equal(35m, details.GetProperty("payment").GetProperty("amount").GetDecimal());
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Single(
            await db
                .AuditEntries.Where(x => x.ResourceId == id && x.Action == "Appointment.Completed")
                .ToListAsync()
        );
    }

    [PostgresFact]
    public async Task Smart_waitlist_is_licensed_scoped_atomic_and_retained_after_revocation()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await leader.GetAsync("/api/smart-scheduling/waitlist")).StatusCode
        );
        await EnableSmartScheduling(world);

        var person = await Employee(world, leader);
        var original = await Resources(world.Clinic);
        var waiting = await Resources(world.Clinic);
        var next = DateTimeOffset.UtcNow.AddDays(2);
        using var booking = await Send(
            leader,
            HttpMethod.Post,
            "/api/appointments",
            Booking(original, person.Practitioner, next.ToString("O")),
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.Created, booking.StatusCode);
        var vacancy = (await booking.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var cancelled = await Send(
            leader,
            HttpMethod.Post,
            $"/api/appointments/{vacancy}/cancel",
            version: 1
        );
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        using var added = await Send(
            leader,
            HttpMethod.Post,
            "/api/smart-scheduling/waitlist",
            new
            {
                patientId = waiting.Patient,
                serviceId = original.Service,
                preferredPractitionerId = person.Practitioner,
                earliestStart = next.ToString("O"),
                latestEnd = next.AddHours(2).ToString("O"),
            }
        );
        Assert.True(added.StatusCode == HttpStatusCode.Created, await added.Content.ReadAsStringAsync());
        var entry = (await added.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var suggestion = Assert.Single(await Suggestions(leader, vacancy));
        Assert.Equal(entry, suggestion.EntryId);
        var approval = Approval(vacancy, suggestion);
        using var employee = await Login(world, person.Username);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await employee.GetAsync("/api/smart-scheduling/waitlist")).StatusCode
        );
        using var otherClinic = await Login(world, clinic: world.SecondClinic);
        using var outside = await Send(
            otherClinic,
            HttpMethod.Post,
            $"/api/smart-scheduling/waitlist/{entry}/approve",
            approval
        );
        Assert.Equal(HttpStatusCode.NotFound, outside.StatusCode);

        int messagesBefore;
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            messagesBefore = await db.Set<OutboxMessage>().CountAsync(m => m.ClinicId == world.Clinic);
        }

        using var changed = await Send(
            leader,
            HttpMethod.Put,
            $"/api/services/{original.Service}",
            new
            {
                name = "Appointment service",
                durationMinutes = 30,
                price = 35,
                version = 1,
            }
        );
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        using var outdated = await Send(
            leader,
            HttpMethod.Post,
            $"/api/smart-scheduling/waitlist/{entry}/approve",
            approval
        );
        Assert.Equal(HttpStatusCode.Conflict, outdated.StatusCode);
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var row = await db.WaitlistEntries.SingleAsync(e => e.Id == entry);
            Assert.Equal("Waiting", row.Status);
            Assert.Equal(suggestion.Version, row.Version);
            Assert.Null(row.AppointmentId);
            Assert.False(await db.Appointments.AnyAsync(a => a.PatientId == waiting.Patient));
            Assert.False(
                await db.AuditEntries.AnyAsync(a => a.ResourceId == entry && a.Action == "Waitlist.Booked")
            );
            Assert.False(
                await db.IdempotencyRecords.AnyAsync(r =>
                    r.ClinicId == world.Clinic && r.Key == $"waitlist:{entry}"
                )
            );
            Assert.Equal(
                messagesBefore,
                await db.Set<OutboxMessage>().CountAsync(m => m.ClinicId == world.Clinic)
            );
        }

        var refreshed = Assert.Single(await Suggestions(leader, vacancy));
        Assert.Equal(suggestion.StartsAt, refreshed.StartsAt);
        Assert.Equal(suggestion.EndsAt.AddMinutes(-15), refreshed.EndsAt);
        approval = Approval(vacancy, refreshed);
        using var secondReception = await Login(world);
        var results = await Task.WhenAll(
            Send(leader, HttpMethod.Post, $"/api/smart-scheduling/waitlist/{entry}/approve", approval),
            Send(
                secondReception,
                HttpMethod.Post,
                $"/api/smart-scheduling/waitlist/{entry}/approve",
                approval
            )
        );
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.PreconditionFailed);
        foreach (var response in results)
        {
            response.Dispose();
        }

        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var row = await db.WaitlistEntries.SingleAsync(e => e.Id == entry);
            Assert.Equal("Booked", row.Status);
            Assert.NotNull(row.AppointmentId);
            var appointment = Assert.Single(
                await db
                    .Appointments.Where(a => a.ClinicId == world.Clinic && a.PatientId == waiting.Patient)
                    .ToListAsync()
            );
            Assert.Equal(refreshed.StartsAt, appointment.StartsAt);
            Assert.Equal(refreshed.EndsAt, appointment.EndsAt);
            Assert.Equal(refreshed.PractitionerId, appointment.PractitionerId);
            Assert.Equal(refreshed.ServiceId, appointment.ServiceId);
        }

        await using (
            var admin = new AdminDbContext(
                new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
            )
        )
        {
            var subId = await admin
                .Subscriptions.Where(s => s.OrganizationId == world.Organization)
                .Select(s => s.Id)
                .SingleAsync();
            var module = await admin.SubscriptionModules.SingleAsync(m =>
                m.SubscriptionId == subId && m.ModuleCode == "SmartScheduling"
            );
            module.Deactivate();
            await admin.SaveChangesAsync();
        }

        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await leader.GetAsync("/api/smart-scheduling/waitlist")).StatusCode
        );
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            Assert.True(
                await scope
                    .ServiceProvider.GetRequiredService<ApplicationDbContext>()
                    .WaitlistEntries.AnyAsync(e => e.Id == entry && e.Status == "Booked")
            );
        }
    }

    [PostgresFact]
    public async Task Smart_waitlist_racing_different_patients_has_one_winner_and_leaves_loser_waiting()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        await EnableSmartScheduling(world);

        var person = await Employee(world, leader);
        var original = await Resources(world.Clinic);
        var next = DateTimeOffset.UtcNow.AddDays(3);
        using var booking = await Send(
            leader,
            HttpMethod.Post,
            "/api/appointments",
            Booking(original, person.Practitioner, next.ToString("O")),
            Guid.NewGuid().ToString()
        );
        var vacancy = (await booking.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var cancelled = await Send(
            leader,
            HttpMethod.Post,
            $"/api/appointments/{vacancy}/cancel",
            version: 1
        );
        var ids = new List<Guid>();
        for (var i = 0; i < 2; i++)
        {
            var patient = await Resources(world.Clinic);
            using var added = await Send(
                leader,
                HttpMethod.Post,
                "/api/smart-scheduling/waitlist",
                new
                {
                    patientId = patient.Patient,
                    serviceId = original.Service,
                    earliestStart = next.ToString("O"),
                    latestEnd = next.AddHours(1).ToString("O"),
                }
            );
            Assert.Equal(HttpStatusCode.Created, added.StatusCode);
            ids.Add((await added.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
        }

        using var other = await Login(world);
        var suggestions = (await Suggestions(leader, vacancy)).ToDictionary(s => s.EntryId);
        var responses = await Task.WhenAll(
            Send(
                leader,
                HttpMethod.Post,
                $"/api/smart-scheduling/waitlist/{ids[0]}/approve",
                Approval(vacancy, suggestions[ids[0]])
            ),
            Send(
                other,
                HttpMethod.Post,
                $"/api/smart-scheduling/waitlist/{ids[1]}/approve",
                Approval(vacancy, suggestions[ids[1]])
            )
        );
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);
        foreach (var response in responses)
        {
            response.Dispose();
        }

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var rows = await db.WaitlistEntries.Where(e => ids.Contains(e.Id)).ToListAsync();
        Assert.Single(rows, e => e.Status == "Booked" && e.AppointmentId != null);
        Assert.Single(rows, e => e.Status == "Waiting" && e.AppointmentId == null && e.Version == 1);
    }

    [PostgresFact]
    public async Task Smart_waitlist_can_list_and_approve_a_vacancy_overlapping_a_pending_online_request()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        await EnableSmartScheduling(world);
        var person = await Employee(world, leader);
        var now = DateTimeOffset.UtcNow;
        var start = now.AddDays(3);
        var waiting = new Patient(world.Organization, "Waiting patient", now);
        var equipment = new Equipment(world.Clinic, "Waitlist machine");
        var service = new Service(world.Clinic, "Waitlist service", 45, 35, equipmentId: equipment.Id);
        Guid vacancy;
        Guid requestId;
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var practitioner = await db.Practitioners.SingleAsync(p =>
                p.ClinicId == world.Clinic && p.Id == person.Practitioner
            );
            Appointment SlotFor(Patient patient) =>
                Appointment.Schedule(world.Clinic, patient, service, practitioner, start, null, null, null);

            var original = new Patient(world.Organization, "Cancelled patient", now);
            var cancelled = SlotFor(original);
            cancelled.Transition(Domain.Enums.AppointmentStatus.Cancelled, now);
            var pending = SlotFor(waiting);
            pending.MarkOnlineRequest(now);
            db.AddRange(equipment, service, original, waiting, cancelled, pending);
            await db.SaveChangesAsync();
            vacancy = cancelled.Id;
            requestId = pending.Id;
        }

        using var added = await Send(
            leader,
            HttpMethod.Post,
            "/api/smart-scheduling/waitlist",
            new AddWaitlistEntry(
                waiting.Id,
                service.Id,
                person.Practitioner,
                start.ToString("O"),
                start.AddHours(1).ToString("O")
            )
        );
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        var entry = (await added.Content.ReadFromJsonAsync<CreatedResourceView>())!;

        const string vacancies = "/api/smart-scheduling/vacancies";
        Assert.Contains((await leader.GetFromJsonAsync<VacancyView[]>(vacancies))!, v => v.Id == vacancy);
        var suggestion = Assert.Single(await Suggestions(leader, vacancy));
        Assert.Equal(entry.Id, suggestion.EntryId);
        Assert.Equal(equipment.Id, suggestion.EquipmentId);
        using var approved = await Send(
            leader,
            HttpMethod.Post,
            $"/api/smart-scheduling/waitlist/{entry.Id}/approve",
            Approval(vacancy, suggestion)
        );
        Assert.Equal(HttpStatusCode.Created, approved.StatusCode);
        var booked = await approved.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(waiting.Id, booked.GetProperty("patientId").GetGuid());
        Assert.False(booked.GetProperty("pendingApproval").GetBoolean());
        Assert.DoesNotContain(
            (await leader.GetFromJsonAsync<VacancyView[]>(vacancies))!,
            v => v.Id == vacancy
        );

        await using var check = fixture.Factory.Services.CreateAsyncScope();
        var store = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.True(
            await store.Appointments.AnyAsync(a =>
                a.ClinicId == world.Clinic && a.Id == requestId && a.PendingApproval
            )
        );
        var row = await store.WaitlistEntries.SingleAsync(e =>
            e.ClinicId == world.Clinic && e.Id == entry.Id
        );
        Assert.Equal("Booked", row.Status);
        Assert.Equal(booked.GetProperty("id").GetGuid(), row.AppointmentId);
    }

    private async Task EnableSmartScheduling(World world)
    {
        await using var admin = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
        );
        var subscription = await admin.Subscriptions.SingleAsync(s => s.OrganizationId == world.Organization);
        admin.SubscriptionModules.Add(
            new SubscriptionModule(
                Guid.NewGuid(),
                subscription.Id,
                SmartSchedulingModule.Code,
                ModuleScope.Organization,
                null,
                DateTimeOffset.UtcNow
            )
        );
        await admin.SaveChangesAsync();
    }

    private static async Task<WaitlistSuggestion[]> Suggestions(HttpClient client, Guid vacancy)
    {
        return (
            await client.GetFromJsonAsync<WaitlistSuggestion[]>(
                $"/api/smart-scheduling/vacancies/{vacancy}/suggestions"
            )
        )!;
    }

    private static ApproveWaitlistSuggestion Approval(Guid vacancy, WaitlistSuggestion suggestion)
    {
        return new ApproveWaitlistSuggestion(
            vacancy,
            suggestion.Version,
            suggestion.StartsAt,
            suggestion.EndsAt,
            suggestion.ServiceId,
            suggestion.PractitionerId,
            suggestion.EquipmentId
        );
    }

    [PostgresFact]
    public async Task Employee_receives_colleague_client_without_clinical_access_and_stale_arrival_is_rejected()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var first = await Employee(world, leader);
        var second = await Employee(world, leader);
        var resources = await Resources(world.Clinic);
        using var booking = await Send(
            leader,
            HttpMethod.Post,
            "/api/appointments",
            Booking(resources, second.Practitioner),
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.Created, booking.StatusCode);
        var id = (await booking.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var employee = await Login(world, first.Username);
        using (
            var withoutGrant = await Send(
                employee,
                HttpMethod.Post,
                $"/api/appointments/{id}/arrival",
                version: 1
            )
        )
        {
            Assert.Equal(HttpStatusCode.NotFound, withoutGrant.StatusCode);
        }

        await GrantTeamAgenda(leader, first.Member.Id);
        using var arrived = await Send(
            employee,
            HttpMethod.Post,
            $"/api/appointments/{id}/arrival",
            version: 1
        );
        Assert.Equal(HttpStatusCode.OK, arrived.StatusCode);
        var view = await arrived.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Arrived", view.GetProperty("attendance").GetString());
        Assert.Equal(2, view.GetProperty("version").GetInt32());
        Assert.False(view.TryGetProperty("expectedPrice", out _));
        Assert.False(view.TryGetProperty("administrativeNotes", out _));
        Assert.False(view.TryGetProperty("payment", out _));
        using var stale = await Send(
            employee,
            HttpMethod.Post,
            $"/api/appointments/{id}/arrival",
            version: 1
        );
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        using var clinical = await Send(
            employee,
            HttpMethod.Post,
            $"/api/appointments/{id}/attendance",
            new { state = "InService" },
            version: 2
        );
        Assert.Equal(HttpStatusCode.NotFound, clinical.StatusCode);
        using var otherWorkspace = await Login(world, clinic: world.SecondClinic);
        using var outside = await Send(
            otherWorkspace,
            HttpMethod.Post,
            $"/api/appointments/{id}/arrival",
            version: 2
        );
        Assert.Equal(HttpStatusCode.NotFound, outside.StatusCode);
        using var foreign = await Login(world, clinic: world.ForeignClinic);
        using var denied = await Send(
            foreign,
            HttpMethod.Post,
            $"/api/appointments/{id}/arrival",
            version: 2
        );
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    [PostgresFact]
    public async Task Today_returns_the_clinic_day_scoped_to_the_employee_and_hides_staff_only_attention()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var first = await Employee(world, leader);
        var second = await Employee(world, leader);
        var resources = await Resources(world.Clinic);
        var (date, noon) = TodayAtNoon();

        using var own = await Send(
            leader,
            HttpMethod.Post,
            "/api/appointments",
            Booking(resources, first.Practitioner, noon),
            Guid.NewGuid().ToString()
        );
        Assert.True(own.StatusCode == HttpStatusCode.Created, await own.Content.ReadAsStringAsync());
        using var colleague = await Send(
            leader,
            HttpMethod.Post,
            "/api/appointments",
            Booking(resources, second.Practitioner, DateTimeOffset.Parse(noon).AddHours(2).ToString("O")),
            Guid.NewGuid().ToString()
        );
        Assert.True(
            colleague.StatusCode == HttpStatusCode.Created,
            await colleague.Content.ReadAsStringAsync()
        );

        var admin = await leader.GetFromJsonAsync<JsonElement>("/api/today");
        Assert.Equal(date, DateOnly.Parse(admin.GetProperty("date").GetString()!));
        var adminAppointments = admin
            .GetProperty("agenda")
            .GetProperty("appointments")
            .EnumerateArray()
            .ToArray();
        Assert.Contains(
            adminAppointments,
            x => x.GetProperty("practitionerId").GetGuid() == first.Practitioner
        );
        Assert.Contains(
            adminAppointments,
            x => x.GetProperty("practitionerId").GetGuid() == second.Practitioner
        );
        var adminKinds = admin
            .GetProperty("attention")
            .EnumerateArray()
            .Select(x => x.GetProperty("kind").GetString())
            .ToArray();
        Assert.Contains("appointments-to-confirm", adminKinds);
        Assert.Contains("cash-not-open", adminKinds);

        using var employee = await Login(world, first.Username);
        var today = await employee.GetFromJsonAsync<JsonElement>("/api/today");
        var ownAppointments = today
            .GetProperty("agenda")
            .GetProperty("appointments")
            .EnumerateArray()
            .ToArray();
        var appointment = Assert.Single(ownAppointments);
        Assert.Equal(first.Practitioner, appointment.GetProperty("practitionerId").GetGuid());
        Assert.False(appointment.TryGetProperty("expectedPrice", out _));
        Assert.False(appointment.TryGetProperty("administrativeNotes", out _));
        Assert.False(appointment.TryGetProperty("patientPhone", out _));
        var employeeKinds = today
            .GetProperty("attention")
            .EnumerateArray()
            .Select(x => x.GetProperty("kind").GetString())
            .ToArray();
        Assert.DoesNotContain("cash-not-open", employeeKinds);
        Assert.DoesNotContain("xd-contacts", employeeKinds);
        Assert.DoesNotContain("online-requests", employeeKinds);
        Assert.DoesNotContain("communication-problems", employeeKinds);
    }

    private static (DateOnly Date, string Instant) TodayAtNoon()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Lisbon");
        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime);
        var local = date.ToDateTime(new TimeOnly(12, 0));
        return (date, new DateTimeOffset(local, zone.GetUtcOffset(local)).ToString("O"));
    }

    private sealed class TenantFactory(string connection, TestXd? xd = null) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            if (xd is not null)
            {
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<IXdIntegrationService>();
                    services.AddSingleton<IXdIntegrationService>(xd);
                });
            }

            builder.UseEnvironment("Development");
            builder.UseSetting("Setup:InitializeOnStart", "false");
            builder.UseSetting("ConnectionStrings:Clinic", connection);
            builder.UseSetting("ConnectionStrings:Admin", connection);
            builder.UseSetting("ConnectionStrings:Entitlements", connection);
            builder.UseSetting(
                "DataProtection:Path",
                Path.Combine(Path.GetTempPath(), "gabineteflow-test-keys")
            );
        }
    }

    [PostgresFact]
    public async Task Leader_resets_a_colleague_password_and_the_colleague_must_choose_their_own()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var person = await Employee(world, leader);

        using var reset = await Send(
            leader,
            HttpMethod.Post,
            $"/api/team/members/{person.Member.Id}/reset-password"
        );
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        Assert.Contains("no-store", reset.Headers.CacheControl?.ToString());
        var temporary = (await reset.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("temporaryPassword")
            .GetString()!;
        Assert.NotEqual(fixture.Password, temporary);

        // The old password no longer works.
        using var stale = world.Factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        stale.DefaultRequestHeaders.Add("X-Establishment-Id", world.Clinic.ToString());
        using var old = await Send(
            stale,
            HttpMethod.Post,
            "/api/auth/login",
            new { username = person.Username, password = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.Unauthorized, old.StatusCode);

        // The temporary one signs in, but only the password change is reachable.
        using var colleague = world.Factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        colleague.DefaultRequestHeaders.Add("X-Establishment-Id", world.Clinic.ToString());
        using var login = await Send(
            colleague,
            HttpMethod.Post,
            "/api/auth/login",
            new { username = person.Username, password = temporary }
        );
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        Assert.True(
            (await colleague.GetFromJsonAsync<JsonElement>("/api/auth/me"))
                .GetProperty("mustChangePassword")
                .GetBoolean()
        );
        using var blocked = await colleague.GetAsync("/api/appointments");
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        Assert.Equal(
            "password_change_required",
            (await blocked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()
        );

        // Wrong current password and weak new password are refused; the account stays restricted.
        using var wrong = await Send(
            colleague,
            HttpMethod.Post,
            "/api/auth/change-password",
            new { currentPassword = "not-it", newPassword = fixture.Password + "x" }
        );
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        using var weak = await Send(
            colleague,
            HttpMethod.Post,
            "/api/auth/change-password",
            new { currentPassword = temporary, newPassword = "short" }
        );
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);
        Assert.True(
            (await colleague.GetFromJsonAsync<JsonElement>("/api/auth/me"))
                .GetProperty("mustChangePassword")
                .GetBoolean()
        );

        var chosen = fixture.Password + "Z1";
        using var changed = await Send(
            colleague,
            HttpMethod.Post,
            "/api/auth/change-password",
            new { currentPassword = temporary, newPassword = chosen }
        );
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        Assert.False(
            (await colleague.GetFromJsonAsync<JsonElement>("/api/auth/me"))
                .GetProperty("mustChangePassword")
                .GetBoolean()
        );
        using var free = await colleague.GetAsync("/api/appointments");
        Assert.False(
            free.StatusCode == HttpStatusCode.Forbidden
                && (await free.Content.ReadAsStringAsync()).Contains("password_change_required")
        );

        // The temporary password is dead and the chosen one works.
        using var again = world.Factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        again.DefaultRequestHeaders.Add("X-Establishment-Id", world.Clinic.ToString());
        using var dead = await Send(
            again,
            HttpMethod.Post,
            "/api/auth/login",
            new { username = person.Username, password = temporary }
        );
        Assert.Equal(HttpStatusCode.Unauthorized, dead.StatusCode);
        using var ok = await Send(
            again,
            HttpMethod.Post,
            "/api/auth/login",
            new { username = person.Username, password = chosen }
        );
        Assert.Equal(HttpStatusCode.NoContent, ok.StatusCode);
    }

    [PostgresFact]
    public async Task Password_reset_unlocks_a_locked_account_and_is_limited_to_non_leader_members_of_the_organization()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var person = await Employee(world, leader);

        // Five wrong passwords lock the account.
        using var locked = world.Factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        locked.DefaultRequestHeaders.Add("X-Establishment-Id", world.Clinic.ToString());
        for (var i = 0; i < 5; i++)
        {
            (
                await Send(
                    locked,
                    HttpMethod.Post,
                    "/api/auth/login",
                    new { username = person.Username, password = "wrong-" + i }
                )
            ).Dispose();
        }

        using var denied = await Send(
            locked,
            HttpMethod.Post,
            "/api/auth/login",
            new { username = person.Username, password = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);

        using var reset = await Send(
            leader,
            HttpMethod.Post,
            $"/api/team/members/{person.Member.Id}/reset-password"
        );
        var temporary = (await reset.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("temporaryPassword")
            .GetString()!;
        using var back = await Send(
            locked,
            HttpMethod.Post,
            "/api/auth/login",
            new { username = person.Username, password = temporary }
        );
        Assert.Equal(HttpStatusCode.NoContent, back.StatusCode);

        // The leader's own account is not reset here, and a colleague cannot reset anyone.
        using var ensured = await Send(leader, HttpMethod.Post, "/api/team/members/self");
        var leaderMember = (await ensured.Content.ReadFromJsonAsync<TeamMemberView>())!.Id;
        using var own = await Send(
            leader,
            HttpMethod.Post,
            $"/api/team/members/{leaderMember}/reset-password"
        );
        Assert.Equal(HttpStatusCode.Conflict, own.StatusCode);
        using var unknown = await Send(
            leader,
            HttpMethod.Post,
            $"/api/team/members/{Guid.NewGuid()}/reset-password"
        );
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        var other = await Employee(world, leader);
        using var colleague = await Login(world, other.Username);
        using var byColleague = await Send(
            colleague,
            HttpMethod.Post,
            $"/api/team/members/{leaderMember}/reset-password"
        );
        Assert.True(
            byColleague.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized,
            byColleague.StatusCode.ToString()
        );
    }

    [PostgresFact]
    public async Task Platform_reset_recovers_a_leader_for_support_stays_inside_the_organization_and_keeps_deactivations()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var person = await Employee(world, leader);
        var leaderId = (await leader.GetFromJsonAsync<JsonElement>("/api/auth/me"))
            .GetProperty("id")
            .GetString()!;

        await using var admin = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
        );
        var service = new Admin.Core.Services.ClinicAccountService(admin, TimeProvider.System);
        var listed = await service.ListAsync(world.Organization, CancellationToken.None);
        Assert.Contains(listed, x => x.UserId == leaderId && x.IsLeader);
        Assert.Contains(listed, x => x.UserName == person.Username && !x.IsLeader);

        // The leader lost their password: the platform gives a temporary one, to be replaced at once.
        var (name, temporary) = await service.ResetPasswordAsync(
            "platform-owner",
            world.Organization,
            leaderId,
            CancellationToken.None
        );
        Assert.Equal("admin", name);
        using var stale = world.Factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        stale.DefaultRequestHeaders.Add("X-Establishment-Id", world.Clinic.ToString());
        using var old = await Send(
            stale,
            HttpMethod.Post,
            "/api/auth/login",
            new { username = "admin", password = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.Unauthorized, old.StatusCode);
        using var fresh = world.Factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        fresh.DefaultRequestHeaders.Add("X-Establishment-Id", world.Clinic.ToString());
        using var login = await Send(
            fresh,
            HttpMethod.Post,
            "/api/auth/login",
            new { username = "admin", password = temporary }
        );
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        Assert.True(
            (await fresh.GetFromJsonAsync<JsonElement>("/api/auth/me"))
                .GetProperty("mustChangePassword")
                .GetBoolean()
        );
        using var blocked = await fresh.GetAsync("/api/team/members");
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        using var changed = await Send(
            fresh,
            HttpMethod.Post,
            "/api/auth/change-password",
            new { currentPassword = temporary, newPassword = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        Assert.False(
            (await fresh.GetFromJsonAsync<JsonElement>("/api/auth/me"))
                .GetProperty("mustChangePassword")
                .GetBoolean()
        );

        // Another organization's accounts are out of reach, and so are unknown ones.
        await Assert.ThrowsAsync<GabineteFlow.Admin.Domain.Exceptions.AdminNotFoundException>(() =>
            service.ResetPasswordAsync(
                "platform-owner",
                world.Organization,
                "not-a-user",
                CancellationToken.None
            )
        );
        await Assert.ThrowsAsync<GabineteFlow.Admin.Domain.Exceptions.AdminNotFoundException>(() =>
            service.ResetPasswordAsync("platform-owner", Guid.NewGuid(), leaderId, CancellationToken.None)
        );

        // The old leader session ended when the stamp rotated.
        using var ended = await leader.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, ended.StatusCode);

        // A member the leader deactivated (lockout far in the future) stays locked out after a reset.
        using var removed = await Send(fresh, HttpMethod.Delete, $"/api/team/members/{person.Member.Id}");
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.DoesNotContain(
            await service.ListAsync(world.Organization, CancellationToken.None),
            x => x.UserName == person.Username
        );
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users;
        Assert.True(
            (await users.AsNoTracking().SingleAsync(x => x.UserName == person.Username)).LockoutEnd
                > DateTimeOffset.UtcNow.AddYears(1)
        );
    }

    [PostgresFact]
    public async Task New_organization_gets_a_real_leader_account_that_must_choose_its_password_and_no_ghost_access()
    {
        await using var factory = new TenantFactory(fixture.Connection);
        await using var admin = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
        );
        // The subscription starts at the creation instant; the API authorizes with the system clock, which
        // Windows time sync can step back by about a second. Creating it a minute earlier keeps login stable.
        var organizations = new Admin.Core.Services.AdminApplicationService(
            new AdminRepository(admin),
            new EarlierClock(TimeSpan.FromMinutes(1))
        );
        var accounts = new Admin.Core.Services.ClinicAccountService(admin, TimeProvider.System);
        var userName = "lider." + Guid.NewGuid().ToString("N")[..8];
        var request = new Admin.Core.Dtos.CreateOrganizationRequest(
            "Nova Empresa Lda",
            null,
            null,
            "Sede",
            "Europe/Lisbon",
            3
        );

        Admin.Core.Dtos.OrganizationView org;
        string temporary;
        await using (var transaction = await admin.Database.BeginTransactionAsync())
        {
            org = await organizations.CreateOrganizationAsync(
                "PlatformOwner",
                request,
                CancellationToken.None
            );
            string name;
            (name, temporary) = await accounts.ProvisionLeaderAsync(
                "PlatformOwner",
                org.Id,
                "  " + userName + " ",
                CancellationToken.None
            );
            Assert.Equal(userName, name);
            await transaction.CommitAsync();
        }

        var establishment = await admin
            .Establishments.AsNoTracking()
            .SingleAsync(x => x.OrganizationId == org.Id);
        // The platform owner is not a clinic account: no access row and no seat taken by a literal "admin".
        Assert.Empty(
            await admin
                .EstablishmentAccesses.AsNoTracking()
                .Where(x => x.OrganizationId == org.Id)
                .ToListAsync()
        );
        Assert.Equal(1, await OrganizationSeats.ActiveUserIds(admin, org.Id).CountAsync());
        Assert.Contains(
            await accounts.ListAsync(org.Id, CancellationToken.None),
            x => x.UserName == userName && x.IsLeader
        );

        // The leader signs in with the temporary password, must replace it, and then runs the organization.
        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        client.DefaultRequestHeaders.Add("X-Establishment-Id", establishment.Id.ToString());
        using var login = await Send(
            client,
            HttpMethod.Post,
            "/api/auth/login",
            new { username = userName, password = temporary }
        );
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        Assert.True(
            (await client.GetFromJsonAsync<JsonElement>("/api/auth/me"))
                .GetProperty("mustChangePassword")
                .GetBoolean()
        );
        using var changed = await Send(
            client,
            HttpMethod.Post,
            "/api/auth/change-password",
            new { currentPassword = temporary, newPassword = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        var establishments = await client.GetFromJsonAsync<JsonElement>("/api/auth/establishments");
        Assert.Contains(
            establishments.EnumerateArray(),
            x => x.GetProperty("id").GetGuid() == establishment.Id
        );
        using var self = await Send(client, HttpMethod.Post, "/api/team/members/self");
        Assert.True(self.IsSuccessStatusCode, self.StatusCode.ToString());

        // One leader per organization, unique account names, and Identity's character rules.
        await Assert.ThrowsAsync<GabineteFlow.Admin.Domain.Exceptions.AdminConflictException>(() =>
            accounts.ProvisionLeaderAsync(
                "PlatformOwner",
                org.Id,
                "outro." + userName,
                CancellationToken.None
            )
        );
        await Assert.ThrowsAsync<GabineteFlow.Admin.Domain.Exceptions.AdminDomainException>(() =>
            accounts.ProvisionLeaderAsync("PlatformOwner", org.Id, "joão silva", CancellationToken.None)
        );

        var before = await admin.Organizations.CountAsync();
        await Assert.ThrowsAsync<GabineteFlow.Admin.Domain.Exceptions.AdminConflictException>(() =>
            organizations.CreateOrganizationAsync(
                "PlatformOwner",
                request with
                {
                    LegalName = "Outra Empresa",
                },
                default
            )
        );
        Assert.Equal(before, await admin.Organizations.CountAsync());
    }

    private sealed class World(
        TenantFactory factory,
        Guid organization,
        Guid clinic,
        Guid secondClinic,
        Guid foreignClinic
    ) : IAsyncDisposable
    {
        public TenantFactory Factory { get; } = factory;
        public Guid Organization { get; } = organization;
        public Guid Clinic { get; } = clinic;
        public Guid SecondClinic { get; } = secondClinic;
        public Guid ForeignClinic { get; } = foreignClinic;

        public ValueTask DisposeAsync()
        {
            return Factory.DisposeAsync();
        }
    }

    private async Task<World> CreateWorld(TestXd? xd = null)
    {
        var now = DateTimeOffset.UtcNow;
        var org = new Organization(Guid.NewGuid(), "Team organization", null, null, now);
        var foreignOrg = new Organization(Guid.NewGuid(), "Other organization", null, null, now);
        var clinic = Guid.NewGuid();
        var secondClinic = Guid.NewGuid();
        var foreignClinic = Guid.NewGuid();
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var adminId = await db.Users.Where(x => x.UserName == "admin").Select(x => x.Id).SingleAsync();
        db.Clinics.AddRange(
            new Clinic(clinic, "Unit A"),
            new Clinic(secondClinic, "Unit B"),
            new Clinic(foreignClinic, "Foreign unit")
        );
        db.ClinicOrganizations.AddRange(
            new ClinicOrganization(clinic, org.Id),
            new ClinicOrganization(secondClinic, org.Id),
            new ClinicOrganization(foreignClinic, foreignOrg.Id)
        );
        await db.SaveChangesAsync();
        await using var admin = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
        );
        await admin.Database.MigrateAsync();
        var sub = new Subscription(
            Guid.NewGuid(),
            org.Id,
            SubscriptionStatus.Active,
            now.AddDays(-1),
            now.AddDays(30),
            10
        );
        admin.AddRange(
            org,
            new Establishment(clinic, org.Id, "Unit A", "Europe/Lisbon", now),
            new Establishment(secondClinic, org.Id, "Unit B", "Europe/Lisbon", now),
            sub,
            new SubscriptionModule(Guid.NewGuid(), sub.Id, "Core", ModuleScope.Organization, null, now),
            new OrganizationLeader(org.Id, adminId)
        );
        await admin.SaveChangesAsync();
        return new World(
            new TenantFactory(fixture.Connection, xd),
            org.Id,
            clinic,
            secondClinic,
            foreignClinic
        );
    }

    private static async Task<HttpResponseMessage> Send(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body = null,
        string? key = null,
        int? version = null
    )
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        using var request = new HttpRequestMessage(method, path)
        {
            Content = body is null ? null : JsonContent.Create(body),
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        if (key is not null)
        {
            request.Headers.Add("Idempotency-Key", key);
        }

        if (version.HasValue)
        {
            request.Headers.Add("If-Match", $"\"{version}\"");
        }

        return await client.SendAsync(request);
    }

    private async Task<HttpClient> Login(World world, string username = "admin", Guid? clinic = null)
    {
        var client = world.Factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        client.DefaultRequestHeaders.Add("X-Establishment-Id", (clinic ?? world.Clinic).ToString());
        using var response = await Send(
            client,
            HttpMethod.Post,
            "/api/auth/login",
            new { username, password = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return client;
    }

    private async Task<(TeamMemberView Member, string Username, Guid Practitioner)> Employee(
        World world,
        HttpClient leader,
        int transfer = 0
    )
    {
        var username = "employee-" + Guid.NewGuid().ToString("N");
        using var created = await Send(
            leader,
            HttpMethod.Post,
            "/api/team/members",
            new CreateTeamMember("Employee", username, fixture.Password, TransferBufferMinutes: transfer)
        );
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var member = (await created.Content.ReadFromJsonAsync<TeamMemberView>())!;
        using var assigned = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{member.Id}/assignments/{world.Clinic}",
            new AssignTeamMember("Practitioner")
        );
        Assert.True(assigned.StatusCode == HttpStatusCode.OK, await assigned.Content.ReadAsStringAsync());
        member = (await assigned.Content.ReadFromJsonAsync<TeamMemberView>())!;
        return (member, username, Assert.Single(member.Assignments).PractitionerId!.Value);
    }

    private static async Task<TeamMemberView> SetPermissions(
        HttpClient leader,
        Guid memberId,
        params string[] permissions
    )
    {
        var members = await leader.GetFromJsonAsync<JsonElement>("/api/team/members?pageSize=100");
        var version = members
            .GetProperty("items")
            .EnumerateArray()
            .Single(x => x.GetProperty("id").GetGuid() == memberId)
            .GetProperty("version")
            .GetInt32();
        using var response = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{memberId}/permissions",
            new SetTeamMemberPermissions(permissions, version)
        );
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<TeamMemberView>())!;
    }

    private static Task<TeamMemberView> GrantTeamAgenda(HttpClient leader, Guid memberId)
    {
        return SetPermissions(leader, memberId, StaffPermissions.TeamAgenda);
    }

    private async Task<(Guid Patient, Guid Service)> Resources(Guid clinic)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var patient = new Patient(
            await db
                .ClinicOrganizations.Where(x => x.ClinicId == clinic)
                .Select(x => x.OrganizationId)
                .SingleAsync(),
            "Appointment patient",
            DateTimeOffset.UtcNow
        );
        var service = new Service(clinic, "Appointment service", 45, 35);
        db.AddRange(patient, service);
        await db.SaveChangesAsync();
        return (patient.Id, service.Id);
    }

    private static object Booking(
        (Guid Patient, Guid Service) resources,
        Guid practitioner,
        string start = "2030-01-07T09:00:00Z"
    )
    {
        return new
        {
            patientId = resources.Patient,
            serviceId = resources.Service,
            practitionerId = practitioner,
            startsAt = start,
        };
    }

    private async Task<Guid> SeedExistingAppointment(
        Guid clinic,
        (Guid Patient, Guid Service) resources,
        Guid practitioner
    )
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var appointment = Appointment.Schedule(
            clinic,
            await db.Patients.SingleAsync(x => x.Id == resources.Patient),
            await db.Services.SingleAsync(x => x.Id == resources.Service),
            await db.Practitioners.SingleAsync(x => x.Id == practitioner),
            DateTimeOffset.Parse("2030-01-07T09:00:00Z"),
            null,
            null,
            null
        );
        db.Appointments.Add(appointment);
        await db.SaveChangesAsync();
        return appointment.Id;
    }

    [PostgresFact]
    public async Task New_bookings_require_an_active_team_profile_but_exact_replay_preserves_history()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var employee = await Employee(world, leader);
        var data = await Resources(world.Clinic);
        var key = Guid.NewGuid().ToString();
        var body = Booking(data, employee.Practitioner, "2020-01-06T09:00:00Z");
        using var created = await Send(leader, HttpMethod.Post, "/api/appointments", body, key);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var disabled = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{employee.Member.Id}",
            new UpdateTeamMember("Employee", false, 0, employee.Member.Version)
        );
        Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);
        using var replay = await Send(leader, HttpMethod.Post, "/api/appointments", body, key);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues("Idempotency-Replayed")));
        Assert.Equal(id, (await replay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
        using var refused = await Send(
            leader,
            HttpMethod.Post,
            "/api/appointments",
            Booking(data, employee.Practitioner),
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        using var details = await leader.GetAsync($"/api/appointments/{id}");
        Assert.Equal(HttpStatusCode.OK, details.StatusCode);
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(1, await db.Appointments.CountAsync(x => x.PractitionerId == employee.Practitioner));
    }

    [PostgresFact]
    public async Task Organization_agenda_uses_team_profiles_reuses_assignments_and_preserves_legacy_bookings()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var employee = await Employee(world, leader);
        Guid legacyId;
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var legacy = new Practitioner(world.Clinic, "Legacy booked professional");
            legacyId = legacy.Id;
            db.Practitioners.AddRange(
                legacy,
                new Practitioner(world.Clinic, "Unlinked test profile"),
                new Practitioner(world.SecondClinic, "Other workspace profile")
            );
            await db.SaveChangesAsync();
        }

        using var changed = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{employee.Member.Id}",
            new UpdateTeamMember("Sofia da equipa", true, 0, employee.Member.Version)
        );
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var updated = (await changed.Content.ReadFromJsonAsync<TeamMemberView>())!;
        using var reassigned = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{employee.Member.Id}/assignments/{world.Clinic}",
            new AssignTeamMember("Practitioner", Version: 1)
        );
        Assert.True(reassigned.StatusCode == HttpStatusCode.OK, await reassigned.Content.ReadAsStringAsync());
        var assignment = (await reassigned.Content.ReadFromJsonAsync<TeamMemberView>())!;
        Assert.Equal(employee.Practitioner, Assert.Single(assignment.Assignments).PractitionerId);

        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            // Both profiles have real hours: the public organization catalogue must still exclude the orphan.
            foreach (var profileId in new[] { employee.Practitioner, legacyId })
            {
                var availability = new Scheduling.Availability.PractitionerAvailability(
                    world.Clinic,
                    profileId,
                    "Europe/Lisbon",
                    new AvailabilityDefinition(true, [new WeeklyWindow(1, 540, 720)], [], 0)
                );
                db.Add(availability);
            }

            await db.SaveChangesAsync();
            var catalogue = await new Infrastructure.Repositories.OnlineBookingRepository(
                db
            ).ListBookablePractitionersAsync(world.Clinic, default);
            Assert.Equal(employee.Practitioner, Assert.Single(catalogue).Id);
        }

        const string range = "?from=2030-01-07T00:00:00Z&to=2030-01-08T00:00:00Z";
        var board = await leader.GetFromJsonAsync<JsonElement>("/api/agenda/team" + range);
        var resource = Assert.Single(board.GetProperty("resources").EnumerateArray());
        Assert.Equal(employee.Practitioner, resource.GetProperty("id").GetGuid());
        Assert.Equal("Sofia da equipa", resource.GetProperty("name").GetString());
        var choices = await leader.GetFromJsonAsync<JsonElement>("/api/practitioners");
        var choice = Assert.Single(choices.EnumerateArray());
        Assert.Equal(employee.Practitioner, choice.GetProperty("id").GetGuid());
        using var divergentName = await Send(
            leader,
            HttpMethod.Put,
            $"/api/practitioners/{employee.Practitioner}",
            new
            {
                name = "Different agenda identity",
                typeId = (Guid?)null,
                version = choice.GetProperty("version").GetInt32(),
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, divergentName.StatusCode);
        using var bare = await Send(leader, HttpMethod.Post, "/api/practitioners", new { name = "Orphan" });
        Assert.Equal(HttpStatusCode.BadRequest, bare.StatusCode);

        var data = await Resources(world.Clinic);
        using var booking = await Send(
            leader,
            HttpMethod.Post,
            "/api/appointments",
            Booking(data, legacyId),
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.NotFound, booking.StatusCode);
        var existingId = await SeedExistingAppointment(world.Clinic, data, legacyId);
        using var details = await leader.GetAsync($"/api/appointments/{existingId}");
        Assert.Equal(HttpStatusCode.OK, details.StatusCode);
        board = await leader.GetFromJsonAsync<JsonElement>("/api/agenda/team" + range);
        var historical = Assert.Single(
            board.GetProperty("resources").EnumerateArray(),
            x => x.GetProperty("id").GetGuid() == legacyId
        );
        Assert.False(historical.GetProperty("active").GetBoolean());
        Assert.Single(board.GetProperty("appointments").EnumerateArray());

        using var deactivated = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{employee.Member.Id}",
            new UpdateTeamMember(updated.Name, false, 0, updated.Version)
        );
        Assert.True(
            deactivated.StatusCode == HttpStatusCode.OK,
            await deactivated.Content.ReadAsStringAsync()
        );
        board = await leader.GetFromJsonAsync<JsonElement>("/api/agenda/team" + range);
        Assert.Equal(
            legacyId,
            Assert.Single(board.GetProperty("resources").EnumerateArray()).GetProperty("id").GetGuid()
        );
        Assert.Empty((await leader.GetFromJsonAsync<JsonElement>("/api/practitioners")).EnumerateArray());
    }

    [PostgresFact]
    public async Task Saving_a_team_member_synchronizes_linked_names_in_both_workspaces()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var employee = await Employee(world, leader);
        var oldDemo = new Practitioner(world.SecondClinic, "DEMO - Ana Silva");
        var unrelated = new Practitioner(world.SecondClinic, oldDemo.Name);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.Practitioners.AddRange(oldDemo, unrelated);
        await db.SaveChangesAsync();

        var endpoint = $"/api/team/members/{employee.Member.Id}";
        var secondAccess = $"{endpoint}/assignments/{world.SecondClinic}";
        using var reused = await Send(
            leader,
            HttpMethod.Put,
            secondAccess,
            new AssignTeamMember("Practitioner", oldDemo.Id)
        );
        Assert.Equal(HttpStatusCode.OK, reused.StatusCode);
        var profilesPath = $"/api/team/establishments/{world.SecondClinic}/agenda-profiles";
        var reusedProfile = Assert.Single(
            (await leader.GetFromJsonAsync<AgendaProfileView[]>(profilesPath))!,
            x => x.Id == oldDemo.Id
        );
        Assert.Equal(employee.Member.Id, reusedProfile.StaffMemberId);
        Assert.Equal(employee.Member.Name, reusedProfile.Name);

        const string name = "Tiago Peixoto";
        using var renamed = await Send(
            leader,
            HttpMethod.Put,
            endpoint,
            new UpdateTeamMember(name, true, 0, employee.Member.Version)
        );
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        var member = (await renamed.Content.ReadFromJsonAsync<TeamMemberView>())!;
        var profiles = await db
            .Practitioners.AsNoTracking()
            .Where(x => x.Id == employee.Practitioner || x.Id == oldDemo.Id)
            .ToListAsync();
        Assert.Equal(2, profiles.Count);
        Assert.All(profiles, x => Assert.Equal(name, x.Name));

        // Model a divergent name left in stored data by an earlier version or import.
        db.ChangeTracker.Clear();
        var stale = await db.Practitioners.SingleAsync(x => x.Id == oldDemo.Id);
        stale.Update("DEMO - Ana Silva", stale.TypeId);
        await db.SaveChangesAsync();

        using var saved = await Send(
            leader,
            HttpMethod.Put,
            endpoint,
            new UpdateTeamMember(name, true, 0, member.Version)
        );
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var listed = (await leader.GetFromJsonAsync<AgendaProfileView[]>(profilesPath))!;
        var repaired = Assert.Single(listed, x => x.Id == oldDemo.Id);
        Assert.Equal(employee.Member.Id, repaired.StaffMemberId);
        Assert.Equal(name, repaired.Name);
        Assert.Equal(unrelated.Name, Assert.Single(listed, x => x.Id == unrelated.Id).Name);
        Assert.Equal(
            2,
            await db.AuditEntries.CountAsync(x =>
                x.ClinicId == world.Clinic && x.ResourceId == member.Id && x.Action == "Team.MemberUpdated"
            )
        );
    }

    [PostgresFact]
    public async Task Leader_can_explicitly_create_a_new_team_profile_only_while_the_current_one_is_unused()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var employee = await Employee(world, leader);
        var path = $"/api/team/members/{employee.Member.Id}/assignments/{world.Clinic}";
        using var created = await Send(
            leader,
            HttpMethod.Put,
            path,
            new
            {
                role = "Practitioner",
                createNewProfile = true,
                version = 1,
            }
        );
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var assignment = Assert.Single(
            (await created.Content.ReadFromJsonAsync<TeamMemberView>())!.Assignments
        );
        var newId = Assert.IsType<Guid>(assignment.PractitionerId);
        Assert.NotEqual(employee.Practitioner, newId);
        var profiles = (
            await leader.GetFromJsonAsync<AgendaProfileView[]>(
                $"/api/team/establishments/{world.Clinic}/agenda-profiles"
            )
        )!;
        var previous = Assert.Single(profiles, x => x.Id == employee.Practitioner);
        Assert.False(previous.Active);
        Assert.Null(previous.StaffMemberId);
        var current = Assert.Single(profiles, x => x.Id == newId);
        Assert.Equal(employee.Member.Id, current.StaffMemberId);
        Assert.Equal(employee.Member.Name, current.Name);

        await SeedExistingAppointment(world.Clinic, await Resources(world.Clinic), newId);
        using var blocked = await Send(
            leader,
            HttpMethod.Put,
            path,
            new
            {
                role = "Practitioner",
                createNewProfile = true,
                version = assignment.Version,
            }
        );
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        profiles = (
            await leader.GetFromJsonAsync<AgendaProfileView[]>(
                $"/api/team/establishments/{world.Clinic}/agenda-profiles"
            )
        )!;
        Assert.Equal(newId, Assert.Single(profiles, x => x.StaffMemberId == employee.Member.Id).Id);
    }

    [PostgresFact]
    public async Task Leader_gives_an_old_agenda_profile_to_a_team_member_only_while_the_current_one_is_unused()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var employee = await Employee(world, leader);
        Guid legacyId,
            otherId;
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var legacy = new Practitioner(world.Clinic, "Perfil antigo com consultas");
            var other = new Practitioner(world.Clinic, "Outro perfil antigo");
            (legacyId, otherId) = (legacy.Id, other.Id);
            db.Practitioners.AddRange(legacy, other);
            await db.SaveChangesAsync();
        }

        var data = await Resources(world.Clinic);
        await SeedExistingAppointment(world.Clinic, data, legacyId);

        // The leader sees whose each profile is and how much history it holds.
        var profiles = await leader.GetFromJsonAsync<AgendaProfileView[]>(
            $"/api/team/establishments/{world.Clinic}/agenda-profiles"
        );
        var old = Assert.Single(profiles!, x => x.Id == legacyId);
        Assert.Null(old.StaffMemberId);
        Assert.Equal((1, 1), (old.Appointments, old.UpcomingAppointments));
        Assert.Equal(
            employee.Member.Id,
            Assert.Single(profiles!, x => x.Id == employee.Practitioner).StaffMemberId
        );
        using (
            var foreign = await leader.GetAsync(
                $"/api/team/establishments/{world.ForeignClinic}/agenda-profiles"
            )
        )
        {
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        }

        const string range = "?from=2030-01-07T00:00:00Z&to=2030-01-08T00:00:00Z";
        var column = Assert.Single(
            (await leader.GetFromJsonAsync<JsonElement>("/api/agenda/team" + range))
                .GetProperty("resources")
                .EnumerateArray(),
            x => x.GetProperty("id").GetGuid() == legacyId
        );
        Assert.False(column.GetProperty("active").GetBoolean());
        Assert.False(column.GetProperty("linked").GetBoolean());

        // The employee's own profile was never used: it gives way to the old one, which keeps its appointment.
        var version = Assert.Single(employee.Member.Assignments).Version;
        using var swapped = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{employee.Member.Id}/assignments/{world.Clinic}",
            new AssignTeamMember("Practitioner", legacyId, version)
        );
        Assert.True(swapped.StatusCode == HttpStatusCode.OK, await swapped.Content.ReadAsStringAsync());
        var assignment = Assert.Single(
            (await swapped.Content.ReadFromJsonAsync<TeamMemberView>())!.Assignments
        );
        Assert.Equal(legacyId, assignment.PractitionerId);
        column = Assert.Single(
            (await leader.GetFromJsonAsync<JsonElement>("/api/agenda/team" + range))
                .GetProperty("resources")
                .EnumerateArray(),
            x => x.GetProperty("id").GetGuid() == legacyId
        );
        Assert.True(column.GetProperty("active").GetBoolean());
        Assert.True(column.GetProperty("linked").GetBoolean());
        Assert.Equal("Employee", column.GetProperty("name").GetString());
        profiles = await leader.GetFromJsonAsync<AgendaProfileView[]>(
            $"/api/team/establishments/{world.Clinic}/agenda-profiles"
        );
        Assert.False(Assert.Single(profiles!, x => x.Id == employee.Practitioner).Active);

        // Now the current profile has history: it is never swapped away.
        using var refused = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{employee.Member.Id}/assignments/{world.Clinic}",
            new AssignTeamMember("Practitioner", otherId, assignment.Version)
        );
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(
            legacyId,
            Assert
                .Single(
                    (await leader.GetFromJsonAsync<JsonElement>("/api/agenda/team" + range))
                        .GetProperty("resources")
                        .EnumerateArray(),
                    x => x.GetProperty("linked").GetBoolean()
                )
                .GetProperty("id")
                .GetGuid()
        );
    }

    [PostgresFact]
    public async Task Leader_grants_the_team_agenda_per_person_and_by_default_employees_see_only_their_own()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var first = await Employee(world, leader);
        var second = await Employee(world, leader);
        var resources = await Resources(world.Clinic);
        using (
            var booking = await Send(
                leader,
                HttpMethod.Post,
                "/api/appointments",
                Booking(resources, second.Practitioner),
                Guid.NewGuid().ToString()
            )
        )
        {
            Assert.Equal(HttpStatusCode.Created, booking.StatusCode);
        }

        const string range = "?from=2030-01-07T00:00:00Z&to=2030-01-08T00:00:00Z";
        const string list = "/api/appointments?from=2030-01-07T00:00:00Z&to=2030-01-08T00:00:00Z";
        using var employee = await Login(world, first.Username);
        using var colleague = await Login(world, second.Username);

        // Default: own agenda only. No board capability, board refused, colleague's booking invisible.
        Assert.DoesNotContain("Agenda.ReadBoard", await Capabilities(employee));
        Assert.Contains("Agenda.ReadOwn", await Capabilities(employee));
        using (var board = await employee.GetAsync("/api/agenda/team" + range))
        {
            Assert.Equal(HttpStatusCode.Forbidden, board.StatusCode);
        }

        Assert.Equal(0, (await employee.GetFromJsonAsync<JsonElement>(list)).GetArrayLength());

        // Employees cannot grant themselves anything; unknown, stale and leader changes are refused.
        using (
            var self = await Send(
                employee,
                HttpMethod.Put,
                $"/api/team/members/{first.Member.Id}/permissions",
                new SetTeamMemberPermissions([StaffPermissions.TeamAgenda], first.Member.Version)
            )
        )
        {
            Assert.Equal(HttpStatusCode.Forbidden, self.StatusCode);
        }

        using (
            var unknown = await Send(
                leader,
                HttpMethod.Put,
                $"/api/team/members/{first.Member.Id}/permissions",
                new SetTeamMemberPermissions(["Finance.Everything"], first.Member.Version)
            )
        )
        {
            Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        }

        using (
            var stale = await Send(
                leader,
                HttpMethod.Put,
                $"/api/team/members/{first.Member.Id}/permissions",
                new SetTeamMemberPermissions([StaffPermissions.TeamAgenda], first.Member.Version - 1)
            )
        )
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        }

        using var leaderSelf = await Send(leader, HttpMethod.Post, "/api/team/members/self");
        var leaderMember = (await leaderSelf.Content.ReadFromJsonAsync<TeamMemberView>())!;
        using (
            var full = await Send(
                leader,
                HttpMethod.Put,
                $"/api/team/members/{leaderMember.Id}/permissions",
                new SetTeamMemberPermissions([], leaderMember.Version)
            )
        )
        {
            Assert.Equal(HttpStatusCode.Conflict, full.StatusCode);
        }

        // Granted to this person: effective on the next request, without signing in again.
        var granted = await GrantTeamAgenda(leader, first.Member.Id);
        Assert.Equal([StaffPermissions.TeamAgenda], granted.Permissions);
        Assert.Contains("Agenda.ReadBoard", await Capabilities(employee));
        var shared = await employee.GetFromJsonAsync<JsonElement>("/api/agenda/team" + range);
        Assert.Single(shared.GetProperty("appointments").EnumerateArray());
        // Only the team board opens: the own-agenda endpoints stay personal.
        Assert.Equal(0, (await employee.GetFromJsonAsync<JsonElement>(list)).GetArrayLength());
        // Per person: the colleague without the grant is still limited to their own agenda.
        using (var other = await colleague.GetAsync("/api/agenda/team" + range))
        {
            Assert.Equal(HttpStatusCode.Forbidden, other.StatusCode);
        }

        // Revoked: the board closes again immediately.
        var revoked = await SetPermissions(leader, first.Member.Id);
        Assert.Empty(revoked.Permissions!);
        using (var closed = await employee.GetAsync("/api/agenda/team" + range))
        {
            Assert.Equal(HttpStatusCode.Forbidden, closed.StatusCode);
        }

        Assert.DoesNotContain("Agenda.ReadBoard", await Capabilities(employee));

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(
            2,
            await db.AuditEntries.CountAsync(x =>
                x.Action == "Team.PermissionsChanged" && x.ResourceId == first.Member.Id
            )
        );
    }

    [PostgresFact]
    public async Task Billed_team_equipment_board_keeps_colleague_sessions_as_occupation_only()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var viewer = await Employee(world, leader);
        var colleague = await Employee(world, leader);

        async Task<(Guid Machine, Guid Service)> MachineService(string label)
        {
            using var machineResponse = await Send(
                leader,
                HttpMethod.Post,
                "/api/equipment",
                new { name = $"Solário {label} " + Guid.NewGuid().ToString("N")[..6], cleanupMinutes = 0 }
            );
            Assert.True(
                machineResponse.StatusCode == HttpStatusCode.Created,
                await machineResponse.Content.ReadAsStringAsync()
            );
            var machine = (await machineResponse.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("id")
                .GetGuid();
            using var serviceResponse = await Send(
                leader,
                HttpMethod.Post,
                "/api/services",
                new
                {
                    name = $"Sessão de máquina {label}",
                    durationMinutes = 20,
                    price = 15,
                    equipmentId = machine,
                    occupiesPractitioner = false,
                }
            );
            Assert.True(
                serviceResponse.StatusCode == HttpStatusCode.Created,
                await serviceResponse.Content.ReadAsStringAsync()
            );
            var service = (await serviceResponse.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("id")
                .GetGuid();
            return (machine, service);
        }

        async Task<Guid> BookMachine(Guid patient, Guid service, Guid practitioner, string startsAt)
        {
            using var response = await Send(
                leader,
                HttpMethod.Post,
                "/api/appointments",
                new
                {
                    patientId = patient,
                    serviceId = service,
                    practitionerId = practitioner,
                    startsAt,
                },
                Guid.NewGuid().ToString()
            );
            Assert.True(
                response.StatusCode == HttpStatusCode.Created,
                await response.Content.ReadAsStringAsync()
            );
            return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        }

        var (colleagueMachine, colleagueService) = await MachineService("colega");
        var (ownMachine, ownService) = await MachineService("proprio");
        var own = await Resources(world.Clinic);
        var theirs = await Resources(world.Clinic);
        var colleagueAppointment = await BookMachine(
            theirs.Patient,
            colleagueService,
            colleague.Practitioner,
            "2030-01-07T10:00:00Z"
        );
        var ownAppointment = await BookMachine(
            own.Patient,
            ownService,
            viewer.Practitioner,
            "2030-01-07T11:00:00Z"
        );

        await SetPermissions(leader, viewer.Member.Id, StaffPermissions.TeamAgendaBilled);
        using var employee = await Login(world, viewer.Username);
        Assert.Contains("Agenda.ReadBoardBilledOnly", await Capabilities(employee));
        var board = await employee.GetFromJsonAsync<JsonElement>("/api/equipment/board?date=2030-01-07");

        JsonElement MachineItem(Guid id)
        {
            return board
                .GetProperty("items")
                .EnumerateArray()
                .Single(x => x.GetProperty("id").GetGuid() == id);
        }

        var colleagueSession = Assert.Single(
            MachineItem(colleagueMachine).GetProperty("sessions").EnumerateArray()
        );
        Assert.Equal(JsonValueKind.Null, colleagueSession.GetProperty("appointmentId").ValueKind);
        Assert.Equal(JsonValueKind.Null, colleagueSession.GetProperty("patientName").ValueKind);
        Assert.Equal(JsonValueKind.Null, colleagueSession.GetProperty("serviceName").ValueKind);
        Assert.Equal("2030-01-07T10:00:00+00:00", colleagueSession.GetProperty("startsAtUtc").GetString());
        Assert.Equal("2030-01-07T10:20:00+00:00", colleagueSession.GetProperty("endsAtUtc").GetString());
        Assert.Equal(20, colleagueSession.GetProperty("durationMinutes").GetInt32());
        Assert.Equal("Scheduled", colleagueSession.GetProperty("status").GetString());
        Assert.DoesNotContain(colleagueAppointment.ToString(), board.GetRawText());
        Assert.DoesNotContain(theirs.Patient.ToString(), board.GetRawText());

        // The employee's own session stays fully identified.
        var ownSession = Assert.Single(MachineItem(ownMachine).GetProperty("sessions").EnumerateArray());
        Assert.Equal(ownAppointment, ownSession.GetProperty("appointmentId").GetGuid());
        Assert.Equal("Appointment patient", ownSession.GetProperty("patientName").GetString());
        Assert.Equal("Sessão de máquina proprio", ownSession.GetProperty("serviceName").GetString());

        // The full team agenda still receives the colleague's identified session.
        var full = await leader.GetFromJsonAsync<JsonElement>("/api/equipment/board?date=2030-01-07");
        var visible = full.GetProperty("items")
            .EnumerateArray()
            .Single(x => x.GetProperty("id").GetGuid() == colleagueMachine)
            .GetProperty("sessions")
            .EnumerateArray()
            .Single();
        Assert.Equal(colleagueAppointment, visible.GetProperty("appointmentId").GetGuid());
        Assert.Equal("Sessão de máquina colega", visible.GetProperty("serviceName").GetString());
        Assert.Equal("Appointment patient", visible.GetProperty("patientName").GetString());
    }

    private static async Task<string[]> Capabilities(HttpClient client)
    {
        return (await client.GetFromJsonAsync<JsonElement>("/api/auth/me"))
            .GetProperty("capabilities")
            .EnumerateArray()
            .Select(x => x.GetString()!)
            .ToArray();
    }

    [PostgresFact]
    public async Task Undo_arrival_requires_current_version_own_booking_and_audits_only_success()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var person = await Employee(world, leader);
        var colleague = await Employee(world, leader);
        using var employee = await Login(world, person.Username);
        using var other = await Login(world, colleague.Username);
        var resources = await Resources(world.Clinic);
        using var created = await Send(
            employee,
            HttpMethod.Post,
            "/api/appointments",
            Booking(resources, person.Practitioner),
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var booking = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = booking.GetProperty("id").GetGuid();
        var path = $"/api/appointments/{id}/attendance";
        using var arrived = await Send(
            employee,
            HttpMethod.Post,
            path,
            new { state = "Arrived" },
            version: 1
        );
        Assert.Equal(HttpStatusCode.OK, arrived.StatusCode);
        using var forbidden = await Send(
            other,
            HttpMethod.Post,
            path,
            new { state = "Expected" },
            version: 2
        );
        Assert.Equal(HttpStatusCode.NotFound, forbidden.StatusCode);
        using var stale = await Send(employee, HttpMethod.Post, path, new { state = "Expected" }, version: 1);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        using var undone = await Send(
            employee,
            HttpMethod.Post,
            path,
            new { state = "Expected" },
            version: 2
        );
        Assert.Equal(HttpStatusCode.OK, undone.StatusCode);
        var updated = await undone.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Expected", updated.GetProperty("attendance").GetString());
        Assert.Equal(3, updated.GetProperty("version").GetInt32());
        Assert.Equal(
            booking.GetProperty("startsAt").GetString(),
            updated.GetProperty("startsAt").GetString()
        );
        Assert.Equal(booking.GetProperty("endsAt").GetString(), updated.GetProperty("endsAt").GetString());
        using var repeated = await Send(
            employee,
            HttpMethod.Post,
            path,
            new { state = "Expected" },
            version: 3
        );
        Assert.Equal(HttpStatusCode.BadRequest, repeated.StatusCode);
        using var again = await Send(employee, HttpMethod.Post, path, new { state = "Arrived" }, version: 3);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        using var started = await Send(
            employee,
            HttpMethod.Post,
            path,
            new { state = "InService" },
            version: 4
        );
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        using var tooLate = await Send(
            employee,
            HttpMethod.Post,
            path,
            new { state = "Expected" },
            version: 5
        );
        Assert.Equal(HttpStatusCode.BadRequest, tooLate.StatusCode);
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(
            4,
            await db.AuditEntries.CountAsync(x =>
                x.ResourceId == id && x.Action == "Appointment.AttendanceChanged"
            )
        );
        var stored = await db.Appointments.SingleAsync(x => x.Id == id);
        Assert.Equal("InService", stored.Attendance);
        Assert.Equal(5, stored.Version);
    }

    [PostgresFact]
    public async Task Different_staff_can_book_the_exact_same_interval_and_share_a_minimal_board()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var first = await Employee(world, leader);
        var second = await Employee(world, leader);
        var a = await Resources(world.Clinic);
        var b = await Resources(world.Clinic);
        using var employee = await Login(world, first.Username);
        using var other = await Login(world, second.Username);
        var responses = await Task.WhenAll(
            Send(
                employee,
                HttpMethod.Post,
                "/api/appointments",
                Booking(a, first.Practitioner),
                Guid.NewGuid().ToString()
            ),
            Send(
                other,
                HttpMethod.Post,
                "/api/appointments",
                Booking(b, second.Practitioner),
                Guid.NewGuid().ToString()
            )
        );
        foreach (var response in responses)
        {
            Assert.True(response.StatusCode == HttpStatusCode.Created, await BookingFailure(response));
            response.Dispose();
        }

        const string range = "?from=2030-01-07T00:00:00Z&to=2030-01-08T00:00:00Z";
        using (var withoutGrant = await employee.GetAsync("/api/agenda/team" + range))
        {
            Assert.Equal(HttpStatusCode.Forbidden, withoutGrant.StatusCode);
        }

        await GrantTeamAgenda(leader, first.Member.Id);
        var board = await employee.GetFromJsonAsync<JsonElement>("/api/agenda/team" + range);
        Assert.Equal(2, board.GetProperty("resources").GetArrayLength());
        var appointments = board.GetProperty("appointments").EnumerateArray().ToArray();
        Assert.Equal(2, appointments.Length);
        Assert.Equal(
            appointments[0].GetProperty("startsAt").GetString(),
            appointments[1].GetProperty("startsAt").GetString()
        );
        Assert.All(
            appointments,
            item =>
            {
                Assert.False(item.TryGetProperty("expectedPrice", out _));
                Assert.False(item.TryGetProperty("administrativeNotes", out _));
            }
        );
        var own = (await employee.GetFromJsonAsync<JsonElement>("/api/appointments" + range))
            .EnumerateArray()
            .Single();
        var ownId = own.GetProperty("id").GetGuid();
        var colleagueId = appointments
            .Single(x => x.GetProperty("practitionerId").GetGuid() == second.Practitioner)
            .GetProperty("id")
            .GetGuid();
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await employee.GetAsync($"/api/appointments/{colleagueId}")).StatusCode
        );
        using var forbidden = await Send(
            employee,
            HttpMethod.Post,
            $"/api/appointments/{colleagueId}/attendance",
            new { state = "Arrived" },
            version: 1
        );
        Assert.Equal(HttpStatusCode.NotFound, forbidden.StatusCode);
        using var arrived = await Send(
            leader,
            HttpMethod.Post,
            $"/api/appointments/{ownId}/attendance",
            new { state = "Arrived" },
            version: 1
        );
        Assert.Equal(HttpStatusCode.OK, arrived.StatusCode);
        Assert.Equal(
            "Arrived",
            (await arrived.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("attendance").GetString()
        );
        using var stale = await Send(
            leader,
            HttpMethod.Post,
            $"/api/appointments/{ownId}/attendance",
            new { state = "InService" },
            version: 1
        );
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        using var started = await Send(
            employee,
            HttpMethod.Post,
            $"/api/appointments/{ownId}/attendance",
            new { state = "InService" },
            version: 2
        );
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        using var backwards = await Send(
            employee,
            HttpMethod.Post,
            $"/api/appointments/{ownId}/attendance",
            new { state = "Arrived" },
            version: 3
        );
        Assert.Equal(HttpStatusCode.BadRequest, backwards.StatusCode);
        using var collision = await Send(
            employee,
            HttpMethod.Post,
            "/api/appointments",
            Booking(b, first.Practitioner),
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.Conflict, collision.StatusCode);
        using var foreign = await Login(world, clinic: world.ForeignClinic);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await foreign.GetAsync("/api/agenda/team" + range)).StatusCode
        );
        using var invalidRange = await employee.GetAsync(
            "/api/agenda/team?from=2030-01-01T00:00:00Z&to=2030-02-01T00:00:00Z"
        );
        Assert.Equal(HttpStatusCode.BadRequest, invalidRange.StatusCode);
    }

    [PostgresFact]
    public async Task Inactive_professional_has_no_agenda_capabilities_and_cannot_book_or_read_agenda()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var member = await Employee(world, leader);
        using var employee = await Login(world, member.Username);
        Assert.Contains(
            "Appointments.Manage",
            (await employee.GetFromJsonAsync<SessionView>("/api/auth/me"))!.Capabilities!
        );
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var practitioner = await db.Practitioners.SingleAsync(x => x.Id == member.Practitioner);
        practitioner.Deactivate();
        await db.SaveChangesAsync();
        var session = (await employee.GetFromJsonAsync<SessionView>("/api/auth/me"))!;
        Assert.True(session.StaffProfileRequired);
        Assert.Null(session.PractitionerId);
        Assert.DoesNotContain("Appointments.Manage", session.Capabilities!);
        Assert.DoesNotContain("Agenda.ReadOwn", session.Capabilities!);
        using var agenda = await employee.GetAsync(
            "/api/appointments?from=2030-01-07T00:00:00Z&to=2030-01-08T00:00:00Z"
        );
        Assert.Equal(HttpStatusCode.Forbidden, agenda.StatusCode);
        var resources = await Resources(world.Clinic);
        using var booking = await Send(
            employee,
            HttpMethod.Post,
            "/api/appointments",
            Booking(resources, member.Practitioner),
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.Forbidden, booking.StatusCode);
        using var logout = await Send(employee, HttpMethod.Post, "/api/auth/logout");
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
    }

    [PostgresFact]
    public async Task Employee_books_and_manages_own_appointments_without_other_staff_or_patient_record_access()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var first = await Employee(world, leader);
        var second = await Employee(world, leader);
        var resources = await Resources(world.Clinic);
        var foreign = await Resources(world.ForeignClinic);
        using var employee = await Login(world, first.Username);
        var session = (await employee.GetFromJsonAsync<SessionView>("/api/auth/me"))!;
        Assert.Contains("Appointments.Manage", session.Capabilities!);
        Assert.DoesNotContain("Patients.Manage", session.Capabilities!);
        Assert.Equal(HttpStatusCode.OK, (await employee.GetAsync("/api/services")).StatusCode);
        var choices = await employee.GetFromJsonAsync<JsonElement>(
            "/api/appointments/patient-options?query=Appointment"
        );
        var choice = Assert.Single(choices.EnumerateArray());
        Assert.Equal(resources.Patient, choice.GetProperty("id").GetGuid());
        Assert.Equal(JsonValueKind.Null, choice.GetProperty("phone").ValueKind);
        Assert.False(choice.TryGetProperty("organizationId", out _));
        Assert.Empty(
            (
                await employee.GetFromJsonAsync<JsonElement>("/api/appointments/patient-options")
            ).EnumerateArray()
        );
        using var foreignPatient = await Send(
            employee,
            HttpMethod.Post,
            "/api/appointments",
            Booking((foreign.Patient, resources.Service), first.Practitioner),
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.NotFound, foreignPatient.StatusCode);
        using var wrongProfessional = await Send(
            employee,
            HttpMethod.Post,
            "/api/appointments",
            Booking(resources, second.Practitioner),
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.Forbidden, wrongProfessional.StatusCode);
        var key = Guid.NewGuid().ToString();
        var body = Booking(resources, first.Practitioner);
        using var created = await Send(employee, HttpMethod.Post, "/api/appointments", body, key);
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var appointment = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = appointment.GetProperty("id").GetGuid();
        Assert.False(appointment.TryGetProperty("administrativeNotes", out _));
        using var replay = await Send(employee, HttpMethod.Post, "/api/appointments", body, key);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        using var moved = await Send(
            employee,
            HttpMethod.Post,
            $"/api/appointments/{id}/reschedule",
            new { startsAt = "2030-01-07T10:00:00Z", durationMinutes = 45 },
            version: 1
        );
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        using var stale = await Send(employee, HttpMethod.Post, $"/api/appointments/{id}/cancel", version: 1);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        using var cancelled = await Send(
            employee,
            HttpMethod.Post,
            $"/api/appointments/{id}/cancel",
            version: 2
        );
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        using var otherBooking = await Send(
            leader,
            HttpMethod.Post,
            "/api/appointments",
            Booking(resources, second.Practitioner),
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.Created, otherBooking.StatusCode);
        var otherId = (await otherBooking.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("id")
            .GetGuid();
        using var forbiddenCancel = await Send(
            employee,
            HttpMethod.Post,
            $"/api/appointments/{otherId}/cancel",
            version: 1
        );
        Assert.Equal(HttpStatusCode.NotFound, forbiddenCancel.StatusCode);
        using var forbiddenMove = await Send(
            employee,
            HttpMethod.Post,
            $"/api/appointments/{otherId}/reschedule",
            new { startsAt = "2030-01-07T11:00:00Z", durationMinutes = 45 },
            version: 1
        );
        Assert.Equal(HttpStatusCode.NotFound, forbiddenMove.StatusCode);
        using var allowedPatient = await Send(
            employee,
            HttpMethod.Post,
            "/api/patients",
            new { name = "Employee Created Patient" }
        );
        Assert.Equal(HttpStatusCode.Created, allowedPatient.StatusCode);
        using var forbiddenPatientUpdate = await Send(
            employee,
            HttpMethod.Put,
            $"/api/patients/{Guid.NewGuid()}",
            new
            {
                name = "Forbidden Update",
                email = (string?)null,
                phone = (string?)null,
                taxNumber = (string?)null,
            }
        );
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenPatientUpdate.StatusCode);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(2, await db.Appointments.CountAsync(x => x.ClinicId == world.Clinic));
        Assert.Equal(
            Domain.Enums.AppointmentStatus.Scheduled,
            (await db.Appointments.SingleAsync(x => x.Id == otherId)).Status
        );
    }

    [PostgresFact]
    public async Task Legacy_subscription_dates_allow_access_and_explicit_suspension_is_observed_without_new_login()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        await using var admin = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
        );
        var sub = await admin.Subscriptions.SingleAsync(x => x.OrganizationId == world.Organization);
        sub.Reactivate(DateTimeOffset.UtcNow.AddDays(-20));
        await admin.SaveChangesAsync();
        using var allowed = await leader.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        var choices = await leader.GetFromJsonAsync<JsonElement>("/api/auth/establishments");
        Assert.Contains(
            choices.EnumerateArray(),
            x => x.GetProperty("id").GetGuid() == world.Clinic && x.GetProperty("operational").GetBoolean()
        );
        sub.Suspend("Fixture suspension", DateTimeOffset.UtcNow);
        await admin.SaveChangesAsync();
        using var blocked = await leader.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        var problem = await blocked.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("SubscriptionSuspended", problem.GetProperty("reason").GetString());
        Assert.True((await admin.Establishments.SingleAsync(x => x.Id == world.Clinic)).Active);
        choices = await leader.GetFromJsonAsync<JsonElement>("/api/auth/establishments");
        Assert.All(
            choices
                .EnumerateArray()
                .Where(x => x.GetProperty("organizationId").GetGuid() == world.Organization),
            x => Assert.False(x.GetProperty("operational").GetBoolean())
        );
        sub.Reactivate();
        await admin.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.OK, (await leader.GetAsync("/api/auth/me")).StatusCode);
        choices = await leader.GetFromJsonAsync<JsonElement>("/api/auth/establishments");
        Assert.Contains(choices.EnumerateArray(), x => x.GetProperty("id").GetGuid() == world.Clinic);
        sub.Cancel(DateTimeOffset.UtcNow);
        await admin.SaveChangesAsync();
        using var cancelled = await leader.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Forbidden, cancelled.StatusCode);
        problem = await cancelled.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("SubscriptionCancelled", problem.GetProperty("reason").GetString());
    }

    [PostgresFact]
    public async Task Employee_email_is_validated_unconfirmed_and_cannot_be_claimed_by_another_account()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var username = "email-" + Guid.NewGuid().ToString("N");
        var email = username + "@example.invalid";
        using var created = await Send(
            leader,
            HttpMethod.Post,
            "/api/team/members",
            new CreateTeamMember(
                "Employee",
                username,
                fixture.Password,
                EstablishmentId: world.Clinic,
                Email: email
            )
        );
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var member = (await created.Content.ReadFromJsonAsync<TeamMemberView>())!;
        Assert.Equal(email, member.Email);
        Assert.False(member.EmailConfirmed);
        using var duplicate = await Send(
            leader,
            HttpMethod.Post,
            "/api/team/members",
            new CreateTeamMember(
                "Employee",
                username + "-other",
                fixture.Password,
                EstablishmentId: world.Clinic,
                Email: email.ToUpperInvariant()
            )
        );
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        using var invalid = await Send(
            leader,
            HttpMethod.Post,
            "/api/team/members",
            new CreateTeamMember("Employee", username + "-invalid", fixture.Password, Email: "not-an-email")
        );
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    [PostgresFact]
    public async Task Deactivation_and_reactivation_keep_account_staff_membership_and_attributed_audit()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var employee = await Employee(world, leader);
        using var disabled = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{employee.Member.Id}",
            new UpdateTeamMember("Employee", false, 0, employee.Member.Version)
        );
        Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);
        var inactive = (await disabled.Content.ReadFromJsonAsync<TeamMemberView>())!;
        Assert.False(inactive.Active);
        Assert.False(Assert.Single(inactive.Assignments).Active);
        using var restored = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{employee.Member.Id}",
            new UpdateTeamMember("Employee", true, 0, inactive.Version)
        );
        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.True(await db.Users.AnyAsync(x => x.Id == employee.Member.UserId));
        Assert.True(await db.StaffMembers.AnyAsync(x => x.Id == employee.Member.Id && x.Active));
        Assert.True(await db.PractitionerStaffLinks.AnyAsync(x => x.StaffMemberId == employee.Member.Id));
        var audits = await db.AuditEntries.Where(x => x.ResourceId == employee.Member.Id).ToListAsync();
        var deactivation = Assert.Single(audits, x => x.Action == "Team.MemberDeactivated");
        var reactivation = Assert.Single(audits, x => x.Action == "Team.MemberReactivated");
        Assert.Equal(deactivation.ActorId, reactivation.ActorId);
        Assert.NotEqual(employee.Member.UserId, deactivation.ActorId);
        Assert.True(reactivation.At >= deactivation.At);
        await using var admin = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
        );
        var access = await admin.EstablishmentAccesses.SingleAsync(x =>
            x.UserId == employee.Member.UserId && x.EstablishmentId == world.Clinic
        );
        Assert.False(access.Active); // Reactivation never silently restores access.
        Assert.True(
            await db.AuditEntries.AnyAsync(x =>
                x.ResourceId == access.Id && x.Action == "Team.AssignmentRevoked"
            )
        );
    }

    [PostgresFact]
    public async Task Leader_is_default_team_member_without_category_extra_account_or_clinical_role()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var userCount = await db.Users.CountAsync();
        var responses = await Task.WhenAll(
            Enumerable.Range(0, 4).Select(_ => Send(leader, HttpMethod.Post, "/api/team/members/self"))
        );
        var ids = new HashSet<Guid>();
        foreach (var response in responses)
        {
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            var member = (await response.Content.ReadFromJsonAsync<TeamMemberView>())!;
            ids.Add(member.Id);
            response.Dispose();
        }

        var id = Assert.Single(ids);
        var staff = await db
            .StaffMembers.AsNoTracking()
            .SingleAsync(x => x.OrganizationId == world.Organization);
        Assert.Equal(id, staff.Id);
        Assert.Equal(userCount, await db.Users.CountAsync());
        Assert.False(await db.PractitionerStaffLinks.AnyAsync(x => x.OrganizationId == world.Organization));
        var session = (await leader.GetFromJsonAsync<SessionView>("/api/auth/me"))!;
        Assert.Contains("Team.Manage", session.Capabilities!);
        Assert.Equal("Leader", session.OrganizationRole);
        var list = await leader.GetFromJsonAsync<JsonElement>("/api/team/members");
        Assert.Equal(
            id,
            Assert.Single(list.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid()
        );
        var employee = await Employee(world, leader);
        using var restricted = await Login(world, employee.Username);
        using var forbidden = await Send(restricted, HttpMethod.Post, "/api/team/members/self");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }

    [PostgresFact]
    public async Task Creating_employee_with_workspace_creates_usable_restricted_account_atomically()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var username = "new-employee-" + Guid.NewGuid().ToString("N");
        using var rejected = await Send(
            leader,
            HttpMethod.Post,
            "/api/team/members",
            new CreateTeamMember("Employee", username, fixture.Password, EstablishmentId: world.ForeignClinic)
        );
        Assert.Equal(HttpStatusCode.NotFound, rejected.StatusCode);
        // Same username succeeds: failed workspace validation did not leave an identity behind.
        using var created = await Send(
            leader,
            HttpMethod.Post,
            "/api/team/members",
            new CreateTeamMember("Employee", username, fixture.Password, EstablishmentId: world.Clinic)
        );
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var member = (await created.Content.ReadFromJsonAsync<TeamMemberView>())!;
        var assignment = Assert.Single(member.Assignments);
        Assert.Equal("Practitioner", assignment.Role);
        Assert.NotNull(assignment.PractitionerId);
        Assert.DoesNotContain(fixture.Password, await created.Content.ReadAsStringAsync());
        using var employee = await Login(world, username);
        var session = (await employee.GetFromJsonAsync<SessionView>("/api/auth/me"))!;
        Assert.Equal(member.Id, session.StaffMemberId);
        Assert.Equal(assignment.PractitionerId, session.PractitionerId);
        Assert.Contains("Agenda.ReadOwn", session.Capabilities!);
        Assert.DoesNotContain("Team.Manage", session.Capabilities!);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await employee.GetAsync("/api/organization/establishments")).StatusCode
        );
        using var edited = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{member.Id}",
            new UpdateTeamMember("Employee updated", true, 0, member.Version)
        );
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        var profiles = await employee.GetFromJsonAsync<JsonElement>("/api/practitioners");
        Assert.Equal(
            "Employee updated",
            Assert.Single(profiles.EnumerateArray()).GetProperty("name").GetString()
        );
    }

    [PostgresFact]
    public async Task Leader_edits_suspends_and_restores_workspace_without_losing_management_access()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        using var other = await Login(world, clinic: world.SecondClinic);
        var update = new UpdateOrganizationEstablishment(
            "Updated unit",
            "Atlantic/Madeira",
            false,
            "Unit B",
            "Europe/Lisbon",
            true
        );
        using var foreign = await Send(
            leader,
            HttpMethod.Put,
            $"/api/organization/establishments/{world.ForeignClinic}",
            update
        );
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        using var suspended = await Send(
            leader,
            HttpMethod.Put,
            $"/api/organization/establishments/{world.SecondClinic}",
            update
        );
        Assert.True(suspended.IsSuccessStatusCode, await suspended.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync("/api/auth/me")).StatusCode);
        var all = await leader.GetFromJsonAsync<JsonElement>("/api/organization/establishments");
        var inactive = all.EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == world.SecondClinic);
        Assert.False(inactive.GetProperty("active").GetBoolean());
        var choices = await leader.GetFromJsonAsync<JsonElement>("/api/auth/establishments");
        Assert.DoesNotContain(
            choices.EnumerateArray(),
            x => x.GetProperty("id").GetGuid() == world.SecondClinic
        );
        using var stale = await Send(
            leader,
            HttpMethod.Put,
            $"/api/organization/establishments/{world.SecondClinic}",
            update
        );
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        using var self = await Send(
            leader,
            HttpMethod.Put,
            $"/api/organization/establishments/{world.Clinic}",
            new UpdateOrganizationEstablishment(
                "Unit A",
                "Europe/Lisbon",
                false,
                "Unit A",
                "Europe/Lisbon",
                true
            )
        );
        Assert.Equal(HttpStatusCode.Conflict, self.StatusCode);
        using var restored = await Send(
            leader,
            HttpMethod.Put,
            $"/api/organization/establishments/{world.SecondClinic}",
            new UpdateOrganizationEstablishment(
                "Updated unit",
                "Atlantic/Madeira",
                true,
                "Updated unit",
                "Atlantic/Madeira",
                false
            )
        );
        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
        var session = (await other.GetFromJsonAsync<SessionView>("/api/auth/me"))!;
        Assert.Equal("Updated unit", session.ClinicName);
        Assert.Equal("Atlantic/Madeira", session.TimeZone);
    }

    [PostgresFact]
    public async Task Changing_time_zone_is_refused_with_409_when_clinic_has_schedules_or_future_appointments_and_allowed_when_empty()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        using var secondClient = await Login(world, clinic: world.SecondClinic);

        // Empty clinic allows time-zone change via both endpoints.
        using var emptyEstablishmentChange = await Send(
            leader,
            HttpMethod.Put,
            $"/api/organization/establishments/{world.SecondClinic}",
            new UpdateOrganizationEstablishment(
                "Unit B",
                "Atlantic/Azores",
                true,
                "Unit B",
                "Europe/Lisbon",
                true
            )
        );
        Assert.Equal(HttpStatusCode.OK, emptyEstablishmentChange.StatusCode);

        var secondWorkspace = (await secondClient.GetFromJsonAsync<WorkspaceView>("/api/workspace"))!;
        using var emptyWorkspaceChange = await Send(
            secondClient,
            HttpMethod.Put,
            "/api/workspace",
            new UpdateWorkspace(
                secondWorkspace.Name,
                "Europe/Lisbon",
                secondWorkspace.Name,
                secondWorkspace.TimeZone,
                Version: secondWorkspace.Version
            )
        );
        Assert.Equal(HttpStatusCode.OK, emptyWorkspaceChange.StatusCode);

        // Configure a practitioner availability schedule on Unit A -> both endpoints must refuse zone change with 409.
        var scheduledPerson = await Employee(world, leader);
        using var savedSchedule = await Send(
            leader,
            HttpMethod.Put,
            $"/api/practitioners/{scheduledPerson.Practitioner}/availability",
            new Scheduling.Availability.AvailabilityDefinition(true, [new WeeklyWindow(1, 540, 1020)], [], 0)
        );
        Assert.Equal(HttpStatusCode.OK, savedSchedule.StatusCode);

        using var establishmentBlockedBySchedule = await Send(
            leader,
            HttpMethod.Put,
            $"/api/organization/establishments/{world.Clinic}",
            new UpdateOrganizationEstablishment(
                "Unit A",
                "Atlantic/Madeira",
                true,
                "Unit A",
                "Europe/Lisbon",
                true
            )
        );
        Assert.Equal(HttpStatusCode.Conflict, establishmentBlockedBySchedule.StatusCode);
        var scheduleProblem = await establishmentBlockedBySchedule.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("DomainRule", scheduleProblem.GetProperty("code").GetString());
        Assert.Contains(
            "suporte",
            scheduleProblem.GetProperty("title").GetString(),
            StringComparison.OrdinalIgnoreCase
        );

        var firstWorkspace = (await leader.GetFromJsonAsync<WorkspaceView>("/api/workspace"))!;
        using var workspaceBlockedBySchedule = await Send(
            leader,
            HttpMethod.Put,
            "/api/workspace",
            new UpdateWorkspace(
                firstWorkspace.Name,
                "Atlantic/Madeira",
                firstWorkspace.Name,
                firstWorkspace.TimeZone,
                Version: firstWorkspace.Version
            )
        );
        Assert.Equal(HttpStatusCode.Conflict, workspaceBlockedBySchedule.StatusCode);

        // Renaming without changing time zone remains allowed even when schedules exist.
        using var renameAllowed = await Send(
            leader,
            HttpMethod.Put,
            $"/api/organization/establishments/{world.Clinic}",
            new UpdateOrganizationEstablishment(
                "Unit A Renomeada",
                "Europe/Lisbon",
                true,
                "Unit A",
                "Europe/Lisbon",
                true
            )
        );
        Assert.Equal(HttpStatusCode.OK, renameAllowed.StatusCode);

        // Add a future appointment on Unit B (which has no schedules) -> both endpoints must refuse zone change with 409.
        var secondResources = await Resources(world.SecondClinic);
        // A practitioner profile in Unit B through the team endpoint, without schedules.
        var username = "unit-b-" + Guid.NewGuid().ToString("N");
        using var createdMember = await Send(
            leader,
            HttpMethod.Post,
            "/api/team/members",
            new CreateTeamMember("Profissional B", username, fixture.Password)
        );
        Assert.Equal(HttpStatusCode.Created, createdMember.StatusCode);
        var memberId = (await createdMember.Content.ReadFromJsonAsync<TeamMemberView>())!.Id;
        using var assignedMember = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{memberId}/assignments/{world.SecondClinic}",
            new AssignTeamMember("Practitioner")
        );
        Assert.Equal(HttpStatusCode.OK, assignedMember.StatusCode);
        var secondPractitioner = Assert
            .Single((await assignedMember.Content.ReadFromJsonAsync<TeamMemberView>())!.Assignments)
            .PractitionerId!.Value;
        var futureStart = DateTimeOffset.UtcNow.AddDays(5).ToString("O");
        using var booked = await Send(
            secondClient,
            HttpMethod.Post,
            "/api/appointments",
            Booking(secondResources, secondPractitioner, futureStart),
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.Created, booked.StatusCode);

        using var establishmentBlockedByAppointment = await Send(
            leader,
            HttpMethod.Put,
            $"/api/organization/establishments/{world.SecondClinic}",
            new UpdateOrganizationEstablishment(
                "Unit B",
                "Atlantic/Madeira",
                true,
                "Unit B",
                "Atlantic/Azores",
                true
            )
        );
        Assert.Equal(HttpStatusCode.Conflict, establishmentBlockedByAppointment.StatusCode);

        var updatedSecondWorkspace = (await secondClient.GetFromJsonAsync<WorkspaceView>("/api/workspace"))!;
        using var workspaceBlockedByAppointment = await Send(
            secondClient,
            HttpMethod.Put,
            "/api/workspace",
            new UpdateWorkspace(
                updatedSecondWorkspace.Name,
                "Atlantic/Madeira",
                updatedSecondWorkspace.Name,
                updatedSecondWorkspace.TimeZone,
                Version: updatedSecondWorkspace.Version
            )
        );
        Assert.Equal(HttpStatusCode.Conflict, workspaceBlockedByAppointment.StatusCode);
    }

    [PostgresFact]
    public async Task Employee_reads_only_own_agenda_and_hours_and_cannot_reach_other_data_or_mutations()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var first = await Employee(world, leader);
        var second = await Employee(world, leader);
        var firstResources = await Resources(world.Clinic);
        var secondResources = await Resources(world.Clinic);
        using var firstBooking = await Send(
            leader,
            HttpMethod.Post,
            "/api/appointments",
            Booking(firstResources, first.Practitioner),
            Guid.NewGuid().ToString()
        );
        using var secondBooking = await Send(
            leader,
            HttpMethod.Post,
            "/api/appointments",
            Booking(secondResources, second.Practitioner),
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.Created, firstBooking.StatusCode);
        Assert.Equal(HttpStatusCode.Created, secondBooking.StatusCode);
        var firstId = (await firstBooking.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("id")
            .GetGuid();
        var secondId = (await secondBooking.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("id")
            .GetGuid();
        using var employee = await Login(world, first.Username);
        var session = (await employee.GetFromJsonAsync<SessionView>("/api/auth/me"))!;
        Assert.Equal(first.Practitioner, session.PractitionerId);
        Assert.Equal(first.Member.Id, session.StaffMemberId);
        Assert.Contains("Agenda.ReadOwn", session.Capabilities!);
        Assert.DoesNotContain("Team.Manage", session.Capabilities!);
        var agenda = await employee.GetFromJsonAsync<JsonElement>(
            "/api/appointments?from=2030-01-07T00:00:00Z&to=2030-01-08T00:00:00Z"
        );
        Assert.Equal(firstId, Assert.Single(agenda.EnumerateArray()).GetProperty("id").GetGuid());
        Assert.False(agenda[0].TryGetProperty("expectedPrice", out _));
        Assert.False(agenda[0].TryGetProperty("administrativeNotes", out _));
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await employee.GetAsync($"/api/appointments/{secondId}")).StatusCode
        );
        var ownDetails = await employee.GetFromJsonAsync<JsonElement>(
            $"/api/appointments/{firstId}?enrichXd=true"
        );
        Assert.False(ownDetails.GetProperty("appointment").TryGetProperty("expectedPrice", out _));
        Assert.False(ownDetails.GetProperty("appointment").TryGetProperty("administrativeNotes", out _));
        Assert.Equal(JsonValueKind.Null, ownDetails.GetProperty("xd").GetProperty("customer").ValueKind);
        Assert.Equal(
            HttpStatusCode.OK,
            (await employee.GetAsync($"/api/practitioners/{first.Practitioner}/availability")).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await employee.GetAsync($"/api/practitioners/{second.Practitioner}/availability")).StatusCode
        );
        foreach (
            var path in new[]
            {
                "/api/patients",
                "/api/cash-register/summary",
                "/api/team/members",
                $"/api/patients/{secondResources.Patient}/clinical-records",
                "/api/workspace",
                "/api/reports/activity?from=2030-01-07&to=2030-01-08",
                "/api/communications/summary",
            }
        )
        {
            using var denied = await employee.GetAsync(path);
            Assert.True(
                denied.StatusCode == HttpStatusCode.Forbidden,
                $"{path}: {denied.StatusCode}; {await denied.Content.ReadAsStringAsync()}"
            );
        }

        using var cancelled = await Send(
            employee,
            HttpMethod.Post,
            $"/api/appointments/{firstId}/cancel",
            version: 1
        );
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        var professionals = await employee.GetFromJsonAsync<JsonElement>("/api/practitioners");
        Assert.Equal(
            first.Practitioner,
            Assert.Single(professionals.EnumerateArray()).GetProperty("id").GetGuid()
        );
        using var otherOrg = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{first.Member.Id}/assignments/{world.ForeignClinic}",
            new AssignTeamMember("Admin")
        );
        Assert.Equal(HttpStatusCode.NotFound, otherOrg.StatusCode);
        using var revoked = await Send(
            leader,
            HttpMethod.Delete,
            $"/api/team/members/{first.Member.Id}/assignments/{world.Clinic}?version=1"
        );
        Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await employee.GetAsync("/api/auth/me")).StatusCode);
    }

    [PostgresFact]
    public async Task Shared_staff_identity_blocks_concurrent_bookings_across_clinics_and_enforces_travel()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        using var otherClinic = await Login(world, clinic: world.SecondClinic);
        var employee = await Employee(world, leader, 15);
        using var assigned = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{employee.Member.Id}/assignments/{world.SecondClinic}",
            new AssignTeamMember("Practitioner")
        );
        Assert.Equal(HttpStatusCode.OK, assigned.StatusCode);
        var member = (await assigned.Content.ReadFromJsonAsync<TeamMemberView>())!;
        var otherPractitioner = member
            .Assignments.Single(x => x.EstablishmentId == world.SecondClinic)
            .PractitionerId!.Value;
        var firstResources = await Resources(world.Clinic);
        var secondResources = await Resources(world.SecondClinic);
        var results = await Task.WhenAll(
            Send(
                leader,
                HttpMethod.Post,
                "/api/appointments",
                Booking(firstResources, employee.Practitioner),
                Guid.NewGuid().ToString()
            ),
            Send(
                otherClinic,
                HttpMethod.Post,
                "/api/appointments",
                Booking(secondResources, otherPractitioner),
                Guid.NewGuid().ToString()
            )
        );
        Assert.Single(results, x => x.StatusCode == HttpStatusCode.Created);
        Assert.Single(results, x => x.StatusCode == HttpStatusCode.Conflict);
        var nextClient = results[0].IsSuccessStatusCode ? otherClinic : leader;
        var nextPractitioner = results[0].IsSuccessStatusCode ? otherPractitioner : employee.Practitioner;
        var nextResources = results[0].IsSuccessStatusCode ? secondResources : firstResources;
        using var travel = await Send(
            nextClient,
            HttpMethod.Post,
            "/api/appointments",
            Booking(nextResources, nextPractitioner, "2030-01-07T09:45:00Z"),
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.Conflict, travel.StatusCode);
        var slots = await nextClient.GetFromJsonAsync<JsonElement>(
            $"/api/availability/slots?practitionerId={nextPractitioner}&serviceId={nextResources.Service}&from=2030-01-07T09:00:00Z&to=2030-01-07T11:00:00Z&stepMinutes=15"
        );
        Assert.Equal(
            DateTimeOffset.Parse("2030-01-07T10:00:00Z"),
            slots.GetProperty("items")[0].GetProperty("startsAt").GetDateTimeOffset()
        );
        using var allowed = await Send(
            nextClient,
            HttpMethod.Post,
            "/api/appointments",
            Booking(nextResources, nextPractitioner, "2030-01-07T10:00:00Z"),
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.Created, allowed.StatusCode);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var persisted = await db
            .Appointments.Where(x =>
                x.StaffOrganizationId == world.Organization && x.StaffMemberId == employee.Member.Id
            )
            .ToListAsync();
        Assert.Equal(2, persisted.Count);
        Assert.All(persisted, booking => Assert.Equal(employee.Member.Id, booking.StaffMemberId));
        foreach (var result in results)
        {
            result.Dispose();
        }
    }

    [PostgresFact]
    public async Task Organization_patient_is_shared_unique_and_has_authorized_history_across_workspaces()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        using var other = await Login(world, clinic: world.SecondClinic);
        using var forged = await Send(
            leader,
            HttpMethod.Post,
            "/api/patients",
            new
            {
                name = "Shared patient",
                taxNumber = "123.456.789",
                organizationId = Guid.NewGuid(),
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        using var created = await Send(
            leader,
            HttpMethod.Post,
            "/api/patients",
            new { name = "Shared patient", taxNumber = "123.456.789" }
        );
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var patient = (await created.Content.ReadFromJsonAsync<PatientView>())!;
        Assert.Equal(world.Organization, patient.OrganizationId);
        Assert.Equal("123456789", patient.TaxNumber);
        var matches = await other.GetFromJsonAsync<PatientView[]>("/api/patients?query=123.456.789");
        Assert.Equal(patient.Id, Assert.Single(matches!).Id);
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync($"/api/patients/{patient.Id}")).StatusCode);
        using var duplicate = await Send(
            other,
            HttpMethod.Post,
            "/api/patients",
            new { name = "Duplicate", taxNumber = "123 456 789" }
        );
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        using var edited = await Send(
            other,
            HttpMethod.Put,
            $"/api/patients/{patient.Id}",
            new UpdatePatient("Shared edited", null, "912345678", "123456789", 1)
        );
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        Assert.Equal(
            "Shared edited",
            (await leader.GetFromJsonAsync<PatientView>($"/api/patients/{patient.Id}"))!.Name
        );

        var first = await Employee(world, leader);
        var second = await Employee(world, leader);
        using var assigned = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{second.Member.Id}/assignments/{world.SecondClinic}",
            new AssignTeamMember("Practitioner")
        );
        var member = (await assigned.Content.ReadFromJsonAsync<TeamMemberView>())!;
        var secondPractitioner = member
            .Assignments.Single(x => x.EstablishmentId == world.SecondClinic)
            .PractitionerId!.Value;
        var a = await Resources(world.Clinic);
        var b = await Resources(world.SecondClinic);
        using var bookingA = await Send(
            leader,
            HttpMethod.Post,
            "/api/appointments",
            Booking((patient.Id, a.Service), first.Practitioner),
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.Created, bookingA.StatusCode);
        using var overlapping = await Send(
            other,
            HttpMethod.Post,
            "/api/appointments",
            Booking((patient.Id, b.Service), secondPractitioner),
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.Conflict, overlapping.StatusCode);
        using var bookingB = await Send(
            other,
            HttpMethod.Post,
            "/api/appointments",
            Booking((patient.Id, b.Service), secondPractitioner, "2030-01-07T10:00:00Z"),
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.Created, bookingB.StatusCode);
        const string agendaRange = "/api/agenda/team?from=2030-01-07T09:15:00Z&to=2030-01-07T10:30:00Z";
        foreach (var (client, booking) in new[] { (leader, bookingA), (other, bookingB) })
        {
            var expected = await booking.Content.ReadFromJsonAsync<JsonElement>();
            var agenda = await client.GetFromJsonAsync<JsonElement>(agendaRange);
            var appointment = Assert.Single(agenda.GetProperty("appointments").EnumerateArray());
            Assert.Equal(expected.GetProperty("id").GetGuid(), appointment.GetProperty("id").GetGuid());
            Assert.Equal(patient.Id, appointment.GetProperty("patientId").GetGuid());
            Assert.Equal("Shared edited", appointment.GetProperty("patientName").GetString());
            Assert.Equal("912345678", appointment.GetProperty("patientPhone").GetString());
        }

        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        json.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
        var history = await leader.GetFromJsonAsync<PagedResult<PatientAppointmentHistoryItem>>(
            $"/api/patients/{patient.Id}/appointments",
            json
        );
        Assert.Equal(2, history!.TotalCount);
        Assert.Equal(2, history.Items.Select(x => x.ClinicId).Distinct().Count());
        using var receptionAccess = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{first.Member.Id}/assignments/{world.Clinic}",
            new AssignTeamMember("Reception", Version: 1)
        );
        Assert.Equal(HttpStatusCode.OK, receptionAccess.StatusCode);
        using var reception = await Login(world, first.Username);
        var scoped = await reception.GetFromJsonAsync<PagedResult<PatientAppointmentHistoryItem>>(
            $"/api/patients/{patient.Id}/appointments",
            json
        );
        Assert.Equal(world.Clinic, Assert.Single(scoped!.Items).ClinicId);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await reception.GetAsync($"/api/patients/{patient.Id}/clinical-records")).StatusCode
        );
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var foreignOrg = await db
            .ClinicOrganizations.Where(x => x.ClinicId == world.ForeignClinic)
            .Select(x => x.OrganizationId)
            .SingleAsync();
        var foreignPatient = new Patient(
            foreignOrg,
            "Foreign patient",
            DateTimeOffset.UtcNow,
            taxNumber: "123456789"
        );
        db.Patients.Add(foreignPatient);
        await db.SaveChangesAsync();
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await leader.GetAsync($"/api/patients/{foreignPatient.Id}")).StatusCode
        );
        var fkError = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                UPDATE "Appointments" SET "PatientId" = {foreignPatient.Id} WHERE "ClinicId" = {world.Clinic} AND "PatientId" = {patient.Id}
                """
            )
        );
        Assert.Equal("23503", fkError.SqlState);
    }

    [PostgresFact]
    public async Task Mismatched_operational_ownership_never_exposes_another_companys_patients()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var foreignOrg = await db
            .ClinicOrganizations.Where(x => x.ClinicId == world.ForeignClinic)
            .Select(x => x.OrganizationId)
            .SingleAsync();
        var patient = new Patient(foreignOrg, "Private foreign patient", DateTimeOffset.UtcNow);
        db.Patients.Add(patient);
        var practitioner = new Practitioner(world.Clinic, "Profissional isolado");
        db.Practitioners.Add(practitioner);
        await db.SaveChangesAsync();
        var resources = await Resources(world.Clinic);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            UPDATE "ClinicOrganizations" SET "OrganizationId" = {foreignOrg} WHERE "ClinicId" = {world.Clinic}
            """
        );
        var article = new Article(
            world.Clinic,
            "Artigo isolado",
            10m,
            23m,
            GabineteFlow.Domain.Enums.ArticleKind.Product
        );
        var packArticle = new Article(
            world.Clinic,
            "Pack isolado",
            50m,
            23m,
            GabineteFlow.Domain.Enums.ArticleKind.Product
        );
        var packTemplate = new SessionPackTemplate(world.Clinic, packArticle.Id, null, 5, null);
        var seedSaleKey = $"seed-{Guid.NewGuid():N}";
        var packSale = Sale.Create(
            world.Clinic,
            [(packArticle, 1)],
            GabineteFlow.Domain.Enums.PaymentMethod.Cash,
            patient.Id,
            "seed",
            DateTimeOffset.UtcNow,
            seedSaleKey
        );
        var pack = new PatientSessionPack(
            world.Clinic,
            patient.Id,
            packTemplate.Id,
            packSale.Id,
            packSale.Lines[0].Id,
            "Pack isolado",
            null,
            5,
            DateTimeOffset.UtcNow,
            null
        );
        var appointmentId = await SeedExistingAppointment(
            world.Clinic,
            (patient.Id, resources.Service),
            practitioner.Id
        );
        db.AddRange(article, packArticle, packTemplate, packSale, pack);
        await db.SaveChangesAsync();
        var search = await leader.GetFromJsonAsync<PatientView[]>("/api/patients");
        Assert.Empty(search!);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await leader.GetAsync($"/api/patients/{patient.Id}")).StatusCode
        );
        using var created = await Send(
            leader,
            HttpMethod.Post,
            "/api/patients",
            new { name = "Must fail closed" }
        );
        Assert.Equal(HttpStatusCode.BadRequest, created.StatusCode);

        // Sales and session packs resolve the same caller-scoped organization: patient sales
        // listing, sale creation (plain and pack-bearing), pack listing and pack redemption all
        // fail closed and leave no sale, cash, pack, ledger or fiscal side effect behind.
        var salesKey = $"sale-{Guid.NewGuid():N}";
        var packSaleKey = $"pack-{Guid.NewGuid():N}";
        var settleKey = $"settle-{Guid.NewGuid():N}";
        var salesBefore = await db.Sales.CountAsync(x => x.ClinicId == world.Clinic);
        var movementsBefore = await db.CashMovements.CountAsync(x => x.ClinicId == world.Clinic);
        var packsBefore = await db.PatientSessionPacks.CountAsync(x => x.ClinicId == world.Clinic);
        var ledgerBefore = await db.SessionPackLedgerEntries.CountAsync(x => x.ClinicId == world.Clinic);
        var fiscalBefore = await db.Set<GabineteFlow.Invoicing.FiscalDocument>()
            .CountAsync(x => x.ClinicId == world.Clinic);

        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await leader.GetAsync($"/api/sales/by-patient/{patient.Id}")).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await leader.GetAsync($"/api/session-packs/patients/{patient.Id}")).StatusCode
        );
        using (
            var sale = await Send(
                leader,
                HttpMethod.Post,
                "/api/sales",
                new
                {
                    method = "Cash",
                    patientId = patient.Id,
                    items = new[] { new { articleId = article.Id, quantity = 1 } },
                },
                key: salesKey
            )
        )
            Assert.Equal(HttpStatusCode.BadRequest, sale.StatusCode);
        using (
            var packSaleRequest = await Send(
                leader,
                HttpMethod.Post,
                "/api/sales",
                new
                {
                    method = "Cash",
                    patientId = patient.Id,
                    items = new[] { new { articleId = packArticle.Id, quantity = 1 } },
                },
                key: packSaleKey
            )
        )
            Assert.Equal(HttpStatusCode.BadRequest, packSaleRequest.StatusCode);
        using (
            var settle = await Send(
                leader,
                HttpMethod.Post,
                $"/api/appointments/{appointmentId}/settle-pack",
                new { },
                key: settleKey
            )
        )
            Assert.Equal(HttpStatusCode.BadRequest, settle.StatusCode);

        Assert.Equal(salesBefore, await db.Sales.CountAsync(x => x.ClinicId == world.Clinic));
        Assert.Equal(movementsBefore, await db.CashMovements.CountAsync(x => x.ClinicId == world.Clinic));
        Assert.Equal(packsBefore, await db.PatientSessionPacks.CountAsync(x => x.ClinicId == world.Clinic));
        Assert.Equal(
            ledgerBefore,
            await db.SessionPackLedgerEntries.CountAsync(x => x.ClinicId == world.Clinic)
        );
        Assert.Equal(
            fiscalBefore,
            await db.Set<GabineteFlow.Invoicing.FiscalDocument>().CountAsync(x => x.ClinicId == world.Clinic)
        );
        Assert.False(
            await db.Sales.AnyAsync(x =>
                x.ClinicId == world.Clinic
                && (x.IdempotencyKey == salesKey || x.IdempotencyKey == packSaleKey)
            )
        );
        var storedPack = await db
            .PatientSessionPacks.AsNoTracking()
            .SingleAsync(x => x.ClinicId == world.Clinic && x.Id == pack.Id);
        Assert.Equal(5, storedPack.RemainingSessions);
        Assert.Null(storedPack.VoidedAtUtc);
        Assert.False(
            await db
                .Appointments.AsNoTracking()
                .Where(x => x.Id == appointmentId)
                .Select(x => x.PaymentRecorded)
                .SingleAsync()
        );

        // Sale reads and the void path apply the same session-organization filter: under
        // ClinicOrganizations drift the foreign-org sale stays invisible and cannot be voided.
        var salesDay = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd");
        var listedSales = await leader.GetFromJsonAsync<JsonElement>($"/api/sales?date={salesDay}");
        Assert.DoesNotContain(
            listedSales.EnumerateArray(),
            x =>
                x.TryGetProperty("patientName", out var name)
                && name.ValueKind == JsonValueKind.String
                && name.GetString() == "Private foreign patient"
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await leader.GetAsync($"/api/sales/{packSale.Id}")).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await leader.GetAsync($"/api/sales/by-key/{seedSaleKey}")).StatusCode
        );
        using (
            var voidAttempt = await Send(
                leader,
                HttpMethod.Post,
                $"/api/sales/{packSale.Id}/void",
                new { reason = "Tentativa fora da organização" }
            )
        )
            Assert.Equal(HttpStatusCode.BadRequest, voidAttempt.StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await leader.GetAsync($"/api/appointments/{appointmentId}/pre-intake")).StatusCode
        );

        var storedSale = await db
            .Sales.AsNoTracking()
            .SingleAsync(x => x.ClinicId == world.Clinic && x.Id == packSale.Id);
        Assert.Null(storedSale.VoidedAt);
        Assert.Equal(salesBefore, await db.Sales.CountAsync(x => x.ClinicId == world.Clinic));
        Assert.Equal(movementsBefore, await db.CashMovements.CountAsync(x => x.ClinicId == world.Clinic));
    }

    [PostgresFact]
    public async Task Administrative_provisioning_persists_clinic_ownership_and_rolls_back_conflicts()
    {
        var now = DateTimeOffset.UtcNow;
        await using var admin = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
        );
        await admin.Database.MigrateAsync();
        var org = new Organization(Guid.NewGuid(), "Provisioned company", null, null, now);
        admin.Organizations.Add(org);
        await admin.SaveChangesAsync();
        var repository = new AdminRepository(admin);
        var establishment = new Establishment(
            Guid.NewGuid(),
            org.Id,
            "Provisioned workspace",
            "Europe/Lisbon",
            now
        );
        await repository.AddEstablishmentAsync(establishment, default);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(
            org.Id,
            (await db.ClinicOrganizations.SingleAsync(x => x.ClinicId == establishment.Id)).OrganizationId
        );
        var conflictingClinic = Guid.NewGuid();
        db.Clinics.Add(new Clinic(conflictingClinic, "Existing different owner"));
        db.ClinicOrganizations.Add(new ClinicOrganization(conflictingClinic, Guid.NewGuid()));
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<GabineteFlow.Admin.Domain.Exceptions.AdminConflictException>(() =>
            repository.AddEstablishmentAsync(
                new Establishment(conflictingClinic, org.Id, "Must roll back", "Europe/Lisbon", now),
                default
            )
        );
        admin.ChangeTracker.Clear();
        Assert.False(await admin.Establishments.AnyAsync(x => x.Id == conflictingClinic));
    }

    [PostgresFact]
    public async Task Leader_creates_internal_workspace_and_assigns_staff_without_creating_another_company()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        using var forged = await Send(
            leader,
            HttpMethod.Post,
            "/api/organization/establishments",
            new { name = "New internal workspace", organizationId = Guid.NewGuid() }
        );
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        using var created = await Send(
            leader,
            HttpMethod.Post,
            "/api/organization/establishments",
            new { name = "New internal workspace" }
        );
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var workspace = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = workspace.GetProperty("id").GetGuid();
        Assert.Equal(world.Organization, workspace.GetProperty("organizationId").GetGuid());
        Assert.Equal("Europe/Lisbon", workspace.GetProperty("timeZone").GetString());
        var choices = await leader.GetFromJsonAsync<JsonElement>("/api/auth/establishments");
        Assert.Contains(choices.EnumerateArray(), x => x.GetProperty("id").GetGuid() == id);
        leader.DefaultRequestHeaders.Remove("X-Establishment-Id");
        leader.DefaultRequestHeaders.Add("X-Establishment-Id", id.ToString());
        using var session = await leader.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, session.StatusCode);
        var employee = await Employee(world, leader);
        using var assigned = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{employee.Member.Id}/assignments/{id}",
            new AssignTeamMember("Reception")
        );
        Assert.Equal(HttpStatusCode.OK, assigned.StatusCode);
        await using var admin = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
        );
        Assert.Equal(3, await admin.Establishments.CountAsync(x => x.OrganizationId == world.Organization));
        Assert.Equal(1, await admin.Subscriptions.CountAsync(x => x.OrganizationId == world.Organization));
        var organization = await admin.Organizations.SingleAsync(x => x.Id == world.Organization);
        Assert.Equal("Team organization", organization.LegalName);
    }

    [PostgresFact]
    public async Task Workspace_creation_rejects_members_and_invalid_data_without_partial_workspaces()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var employee = await Employee(world, leader);
        using var promoted = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{employee.Member.Id}/assignments/{world.Clinic}",
            new AssignTeamMember("Admin", Version: 1)
        );
        Assert.Equal(HttpStatusCode.OK, promoted.StatusCode);
        using var member = await Login(world, employee.Username);
        using var forbidden = await Send(
            member,
            HttpMethod.Post,
            "/api/organization/establishments",
            new { name = "Forbidden" }
        );
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using var invalid = await Send(
            leader,
            HttpMethod.Post,
            "/api/organization/establishments",
            new { name = "Invalid", timeZone = "Invalid/Zone" }
        );
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        await using var admin = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
        );
        Assert.Equal(2, await admin.Establishments.CountAsync(x => x.OrganizationId == world.Organization));
    }

    [PostgresFact]
    public async Task Weak_password_rolls_back_and_parallel_updates_have_one_winner()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var username = "weak-" + Guid.NewGuid().ToString("N");
        using var weak = await Send(
            leader,
            HttpMethod.Post,
            "/api/team/members",
            new CreateTeamMember("Weak", username, "weak")
        );
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.False(await db.Users.AnyAsync(x => x.UserName == username));
        var employee = await Employee(world, leader);
        using var otherLeader = await Login(world);
        var updates = await Task.WhenAll(
            Send(
                leader,
                HttpMethod.Put,
                $"/api/team/members/{employee.Member.Id}",
                new UpdateTeamMember("One", true, 5, 1)
            ),
            Send(
                otherLeader,
                HttpMethod.Put,
                $"/api/team/members/{employee.Member.Id}",
                new UpdateTeamMember("Two", true, 10, 1)
            )
        );
        Assert.Single(updates, x => x.StatusCode == HttpStatusCode.OK);
        Assert.Single(updates, x => x.StatusCode == HttpStatusCode.PreconditionFailed);
        var listed = await leader.GetFromJsonAsync<JsonElement>("/api/team/members");
        Assert.Equal(1, listed.GetProperty("totalCount").GetInt32());
        foreach (var update in updates)
        {
            update.Dispose();
        }
    }

    private async Task<string> BookingFailure(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        if ((int)response.StatusCode < 500)
        {
            return body;
        }

        await using var db = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
        );
        var errors = await db
            .PlatformErrors.OrderByDescending(x => x.CreatedAt)
            .Take(3)
            .Select(x => x.ExceptionType + ": " + x.Message + "\n" + x.StackTrace)
            .ToListAsync();
        return body + "\n" + string.Join("\n", errors);
    }

    [PostgresFact]
    public async Task Support_contact_reaches_only_managers_of_this_installation_and_only_once_configured()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var employee = await Employee(world, leader);
        var manager = await Member(world, leader, "Admin");
        var reception = await Member(world, leader, "Reception");
        using var employeeClient = await Login(world, employee.Username);
        using var managerClient = await Login(world, manager);
        using var receptionClient = await Login(world, reception);

        // Not configured: nobody receives a contact, so the app hides the entry.
        foreach (var client in new[] { leader, managerClient, employeeClient, receptionClient })
        {
            Assert.Null((await client.GetFromJsonAsync<SessionView>("/api/auth/me"))!.SupportContact);
        }

        await using (var admin = AdminContext())
        {
            var organization = await admin.Organizations.SingleAsync(x => x.Id == world.Organization);
            organization.UpdateSupportContact(
                "Suporte GabineteFlow",
                "210000000",
                "910000000",
                "suporte@example.test",
                "Dias úteis, 9h–19h"
            );
            await admin.SaveChangesAsync();
        }

        var expected = new SupportContactView(
            "Suporte GabineteFlow",
            "+351210000000",
            "+351910000000",
            "suporte@example.test",
            "Dias úteis, 9h–19h"
        );
        Assert.Equal(expected, (await leader.GetFromJsonAsync<SessionView>("/api/auth/me"))!.SupportContact);
        // The Angular client reads these exact names; a case-insensitive deserialiser would hide a mismatch.
        var raw = await leader.GetStringAsync("/api/auth/me");
        foreach (var name in new[] { "displayName", "phone", "whatsapp", "email", "schedule" })
        {
            Assert.Contains($"\"{name}\":", raw);
        }

        Assert.DoesNotContain("\"whatsApp\"", raw);
        Assert.Equal(
            expected,
            (await managerClient.GetFromJsonAsync<SessionView>("/api/auth/me"))!.SupportContact
        );
        foreach (var client in new[] { employeeClient, receptionClient })
        {
            var body = await client.GetStringAsync("/api/auth/me");
            Assert.DoesNotContain("supportContact\":{", body);
            Assert.DoesNotContain("+351910000000", body);
            Assert.DoesNotContain("suporte@example.test", body);
        }

        // A second company's contact is never served: the read is tied to the session's company and to a
        // single-company installation, so a foreign row makes the session fail closed instead of leaking.
        await using (var admin = AdminContext())
        {
            var foreign = new Organization(
                Guid.NewGuid(),
                "Other installation",
                null,
                null,
                DateTimeOffset.UtcNow
            );
            foreign.UpdateSupportContact("Outro suporte", "+351930000000", null, "outro@example.test", null);
            admin.Organizations.Add(foreign);
            await admin.SaveChangesAsync();
        }

        using var mixed = await leader.GetAsync("/api/auth/me");
        var mixedBody = await mixed.Content.ReadAsStringAsync();
        Assert.DoesNotContain("+351930000000", mixedBody);
        Assert.DoesNotContain("outro@example.test", mixedBody);
        Assert.DoesNotContain("+351910000000", mixedBody);
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var source = scope.ServiceProvider.GetRequiredService<IInstallationSupportContact>();
        Assert.Null(await source.GetAsync(world.Organization, CancellationToken.None));
        Assert.Null(await source.GetAsync(Guid.NewGuid(), CancellationToken.None));
    }

    [PostgresFact]
    public async Task ResetPassword_is_refused_when_subscription_is_suspended()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var username = "reset-sub-" + Guid.NewGuid().ToString("N");
        using var created = await Send(
            leader,
            HttpMethod.Post,
            "/api/team/members",
            new CreateTeamMember("Colaborador Suspenso", username, fixture.Password)
        );
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var member = (await created.Content.ReadFromJsonAsync<TeamMemberView>())!;

        string leaderUserId;
        await using (var admin = AdminContext())
        {
            leaderUserId = (
                await admin.OrganizationLeaders.SingleAsync(x =>
                    x.OrganizationId == world.Organization && x.Active
                )
            ).UserId;
            var sub = await admin.Subscriptions.SingleAsync(x => x.OrganizationId == world.Organization);
            sub.Suspend("Suspensão de teste", DateTimeOffset.UtcNow);
            await admin.SaveChangesAsync();
        }

        await using var scope = world.Factory.Services.CreateAsyncScope();
        var httpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        httpContext.Features.Set(
            new EstablishmentExecutionContext(
                world.Organization,
                world.Clinic,
                leaderUserId,
                "Admin",
                new HashSet<string> { "Core" },
                "Leader"
            )
        );
        scope
            .ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Http.IHttpContextAccessor>()
            .HttpContext = httpContext;
        var teamService = scope.ServiceProvider.GetRequiredService<ITeamAdministrationService>();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            teamService.ResetPasswordAsync(member.Id, CancellationToken.None)
        );

        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.False(
            await db.AuditEntries.AnyAsync(x => x.Action == "Team.PasswordReset" && x.ResourceId == member.Id)
        );
    }

    private AdminDbContext AdminContext()
    {
        return new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
        );
    }

    private async Task<string> Member(World world, HttpClient leader, string role)
    {
        var username = role.ToLowerInvariant() + "-" + Guid.NewGuid().ToString("N");
        using var created = await Send(
            leader,
            HttpMethod.Post,
            "/api/team/members",
            new CreateTeamMember(role, username, fixture.Password)
        );
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var member = (await created.Content.ReadFromJsonAsync<TeamMemberView>())!;
        using var assigned = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{member.Id}/assignments/{world.Clinic}",
            new AssignTeamMember(role)
        );
        Assert.True(assigned.StatusCode == HttpStatusCode.OK, await assigned.Content.ReadAsStringAsync());
        return username;
    }
}

/// <summary>Clock shifted into the past so a subscription created "now" stays started when the
/// authorization check reads the system clock, which Windows time sync can step back.</summary>
internal sealed class EarlierClock(TimeSpan offset) : TimeProvider
{
    public override DateTimeOffset GetUtcNow()
    {
        return System.GetUtcNow() - offset;
    }
}
