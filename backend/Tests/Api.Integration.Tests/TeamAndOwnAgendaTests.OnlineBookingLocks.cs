using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Repositories;
using GabineteFlow.Scheduling.Availability;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

public sealed partial class TeamAndOwnAgendaTests
{
    private const string PortalOwner = "portal-lock-owner";

    private sealed record OnlinePage(
        string Slug,
        Guid Service,
        Guid Practitioner,
        Guid StaffMember,
        DateTimeOffset[] Slots,
        DateOnly Day
    );

    [PostgresFact]
    public async Task Accepting_a_proposal_while_the_leader_renames_the_establishment_completes_both()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var page = await PublishOnlinePage(world, leader);
        await RequestOnline(world, page, page.Slots[0]);
        var pending = Assert.Single(
            (await leader.GetFromJsonAsync<JsonElement[]>("/api/online-booking/requests"))!
        );
        var appointmentId = pending.GetProperty("id").GetGuid();
        var proposedStart = page.Slots.First(x => x >= page.Slots[0].AddHours(1));
        using var proposal = await Send(
            leader,
            HttpMethod.Post,
            $"/api/online-booking/requests/{appointmentId}/propose",
            new ProposeOnlineRequest(proposedStart.ToString("O")),
            version: pending.GetProperty("version").GetInt32()
        );
        Assert.Equal(HttpStatusCode.OK, proposal.StatusCode);

        // The edit queues for the clinic lock first, so the acceptance runs right after it.
        await using var held = await HoldClinicSchedule(world.Clinic);
        var rename = Send(
            leader,
            HttpMethod.Put,
            $"/api/organization/establishments/{world.Clinic}",
            new UpdateOrganizationEstablishment(
                "Unit A renamed",
                "Europe/Lisbon",
                true,
                "Unit A",
                "Europe/Lisbon",
                true
            )
        );
        await held.WaitForQueued(1, rename);
        var accept = WithPortal(
            world,
            async (portal, target) =>
                await portal.AcceptProposalAsync(target, PortalOwner, appointmentId, 1, default),
            page.Slug
        );
        await held.WaitForQueued(2, accept);
        await held.Release();

        using var renamed = await rename;
        Assert.True(renamed.IsSuccessStatusCode, await renamed.Content.ReadAsStringAsync());
        Assert.Equal(PortalBookingStatus.Accepted, (await accept).Status);
    }

    [PostgresFact]
    public async Task Online_request_for_a_slot_withdrawn_during_the_search_is_refused_without_writing()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var page = await PublishOnlinePage(world, leader);

        // The withdrawal queues first; the request searches the old hours and commits after it.
        await using var held = await HoldClinicSchedule(world.Clinic);
        var withdrawal = Send(
            leader,
            HttpMethod.Put,
            $"/api/practitioners/{page.Practitioner}/availability",
            new AvailabilityDefinition(true, [new WeeklyWindow(2, 9 * 60, 12 * 60)], [], 1)
        );
        await held.WaitForQueued(1, withdrawal);
        var request = RequestOnline(world, page, page.Slots[0]);
        await held.WaitForQueued(2, request);
        await held.Release();

        using var withdrawn = await withdrawal;
        Assert.Equal(HttpStatusCode.OK, withdrawn.StatusCode);
        await Assert.ThrowsAsync<ConflictException>(() => request);
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.False(await db.Appointments.AnyAsync(x => x.ClinicId == world.Clinic));
        Assert.False(await db.Patients.AnyAsync(x => x.Phone == "918200001"));
        Assert.False(await db.PublicBookingSubmissions.AnyAsync(x => x.ClinicId == world.Clinic));
    }

    [PostgresFact]
    public async Task Online_request_refuses_slot_taken_concurrently_for_the_same_staff_in_another_clinic()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        using var otherClinic = await Login(world, clinic: world.SecondClinic);
        var page = await PublishOnlinePage(world, leader);
        using var assigned = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{page.StaffMember}/assignments/{world.SecondClinic}",
            new AssignTeamMember("Practitioner")
        );
        Assert.Equal(HttpStatusCode.OK, assigned.StatusCode);
        var otherPractitioner = (await assigned.Content.ReadFromJsonAsync<TeamMemberView>())!
            .Assignments.Single(x => x.EstablishmentId == world.SecondClinic)
            .PractitionerId!.Value;
        var otherResources = await Resources(world.SecondClinic);

        // Hold the organization-wide staff lock so Clinic B commits between Clinic A's initial check and save.
        await using var held = await HoldLock(db =>
            StaffConcurrency.LockAsync(db, world.Organization, page.StaffMember, default)
        );
        var otherBooking = Send(
            otherClinic,
            HttpMethod.Post,
            "/api/appointments",
            Booking(otherResources, otherPractitioner, page.Slots[0].ToString("O")),
            Guid.NewGuid().ToString("N")
        );
        await held.WaitForQueued(1, otherBooking);
        var request = RequestOnline(world, page, page.Slots[0]);
        await held.WaitForQueued(2, request);
        await held.Release();

        using var booked = await otherBooking;
        Assert.Equal(HttpStatusCode.Created, booked.StatusCode);
        await Assert.ThrowsAsync<ConflictException>(() => request);
        await AssertNoOnlineRequestWritten(world.Factory, world.Clinic);
    }

    [PostgresFact]
    public async Task Online_request_refuses_slot_invalidated_by_concurrent_service_duration_increase()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var page = await PublishOnlinePage(world, leader);

        // The last 45-minute slot fits until 12:00; lengthening the service to 60 minutes pushes it past closing.
        await using var held = await HoldLock(db =>
            AvailabilityRepository.LockServiceAsync(db, world.Clinic, page.Service, default)
        );
        var durationChange = Send(
            leader,
            HttpMethod.Put,
            $"/api/services/{page.Service}",
            new UpdateService("Appointment service", 60, 35, null, 1)
        );
        await held.WaitForQueued(1, durationChange);
        var request = RequestOnline(world, page, page.Slots[^1]);
        await held.WaitForQueued(2, request);
        await held.Release();

        using var updated = await durationChange;
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        await Assert.ThrowsAsync<ConflictException>(() => request);
        await AssertNoOnlineRequestWritten(world.Factory, world.Clinic);
    }

    [PostgresFact]
    public async Task Online_request_refuses_slot_crossing_clinic_midnight_after_concurrent_duration_increase()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        ServiceView service;
        using (
            var createdService = await Send(
                leader,
                HttpMethod.Post,
                "/api/services",
                new CreateService("Meia-noite lock", 30, 35)
            )
        )
        {
            Assert.Equal(HttpStatusCode.Created, createdService.StatusCode);
            service = (await createdService.Content.ReadFromJsonAsync<ServiceView>())!;
        }

        var day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7);
        while (day.DayOfWeek != DayOfWeek.Monday)
            day = day.AddDays(1);
        var page = await PublishOnlinePage(
            world,
            leader,
            service.Id,
            day,
            [
                new WeeklyWindow((int)day.DayOfWeek, 22 * 60, 24 * 60),
                new WeeklyWindow((int)day.AddDays(1).DayOfWeek, 0, 2 * 60),
            ]
        );
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Lisbon");
        var dayEndUtc = GabineteFlow.Domain.Rules.LocalDayStartUtc(day.AddDays(1), zone);
        var start = dayEndUtc.AddMinutes(-30); // 23:30 local with a 30-minute service ends at 00:00.
        Assert.Contains(page.Slots, slot => slot == start);

        // The last 30-minute slot fits until clinic midnight; lengthening the service to 60 minutes crosses it.
        await using var held = await HoldLock(db =>
            AvailabilityRepository.LockServiceAsync(db, world.Clinic, page.Service, default)
        );
        var durationChange = Send(
            leader,
            HttpMethod.Put,
            $"/api/services/{page.Service}",
            new UpdateService(service.Name, 60, service.Price, null, service.Version)
        );
        await held.WaitForQueued(1, durationChange);
        var request = RequestOnline(world, page, start);
        await held.WaitForQueued(2, request);
        await held.Release();

        using var updated = await durationChange;
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        await Assert.ThrowsAsync<ConflictException>(() => request);
        await AssertNoOnlineRequestWritten(world.Factory, world.Clinic);
    }

    [PostgresFact]
    public async Task Online_request_refuses_slot_overlapped_by_concurrent_equipment_cleanup_increase()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var (equipmentId, serviceId) = await CreateMachineService(leader);
        var page = await PublishOnlinePage(world, leader, serviceId);
        var colleague = (await Employee(world, leader)).Practitioner;
        var patientId = (await Resources(world.Clinic)).Patient;
        // Occupy the machine right after the first 30-minute slot; zero cleanup leaves 09:00-09:30 free.
        using var nextSession = await Send(
            leader,
            HttpMethod.Post,
            "/api/appointments",
            Booking((patientId, serviceId), colleague, page.Slots[2].ToString("O")),
            Guid.NewGuid().ToString("N")
        );
        Assert.Equal(HttpStatusCode.Created, nextSession.StatusCode);

        await using var held = await HoldLock(db =>
            AvailabilityRepository.LockEquipmentAsync(db, world.Clinic, equipmentId, default)
        );
        var cleanupChange = Send(
            leader,
            HttpMethod.Put,
            $"/api/equipment/{equipmentId}",
            new UpdateEquipment("Laser lock test", true, 1) { CleanupMinutes = 15 }
        );
        await held.WaitForQueued(1, cleanupChange);
        var request = RequestOnline(world, page, page.Slots[0]);
        await held.WaitForQueued(2, request);
        await held.Release();

        using var updated = await cleanupChange;
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        await Assert.ThrowsAsync<ConflictException>(() => request);
        await AssertNoOnlineRequestWritten(world.Factory, world.Clinic, expectedAcceptedBookings: 1);
    }

    [PostgresFact]
    public async Task Online_request_refuses_slot_when_service_is_deactivated_concurrently()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var page = await PublishOnlinePage(world, leader);

        await using var held = await HoldLock(db =>
            AvailabilityRepository.LockServiceAsync(db, world.Clinic, page.Service, default)
        );
        var deactivate = Send(
            leader,
            HttpMethod.Put,
            $"/api/services/{page.Service}/active",
            new ChangeActive(false, 1)
        );
        await held.WaitForQueued(1, deactivate);
        var request = RequestOnline(world, page, page.Slots[0]);
        await held.WaitForQueued(2, request);
        await held.Release();

        using var deactivated = await deactivate;
        Assert.Equal(HttpStatusCode.OK, deactivated.StatusCode);
        await Assert.ThrowsAsync<ConflictException>(() => request);
        await AssertNoOnlineRequestWritten(world.Factory, world.Clinic);
    }

    private static async Task<(Guid EquipmentId, Guid ServiceId)> CreateMachineService(HttpClient leader)
    {
        using var createdEquipment = await Send(
            leader,
            HttpMethod.Post,
            "/api/equipment",
            new CreateEquipment("Laser lock test", CleanupMinutes: 0)
        );
        Assert.Equal(HttpStatusCode.Created, createdEquipment.StatusCode);
        var equipmentId = (await createdEquipment.Content.ReadFromJsonAsync<EquipmentView>())!.Id;
        using var createdService = await Send(
            leader,
            HttpMethod.Post,
            "/api/services",
            new CreateService("Sessão laser", 30, 40, null, equipmentId)
        );
        Assert.Equal(HttpStatusCode.Created, createdService.StatusCode);
        var serviceId = (await createdService.Content.ReadFromJsonAsync<ServiceView>())!.Id;
        return (equipmentId, serviceId);
    }

    private static async Task AssertNoOnlineRequestWritten(
        Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> factory,
        Guid clinic,
        int expectedAcceptedBookings = 0
    )
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.False(await db.Appointments.AnyAsync(x => x.ClinicId == clinic && x.PendingApproval));
        Assert.Equal(
            expectedAcceptedBookings,
            await db.Appointments.CountAsync(x => x.ClinicId == clinic && !x.PendingApproval)
        );
        Assert.False(await db.Patients.AnyAsync(x => x.Phone == "918200001"));
        Assert.False(await db.PublicBookingSubmissions.AnyAsync(x => x.ClinicId == clinic));
    }

    private async Task<OnlinePage> PublishOnlinePage(
        World world,
        HttpClient leader,
        Guid? existingServiceId = null,
        DateOnly? specificDay = null,
        IReadOnlyList<WeeklyWindow>? windows = null
    )
    {
        await using (
            var admin = new AdminDbContext(
                new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
            )
        )
        {
            var subscription = await admin.Subscriptions.SingleAsync(x =>
                x.OrganizationId == world.Organization
            );
            admin.Add(
                new SubscriptionModule(
                    Guid.NewGuid(),
                    subscription.Id,
                    "OnlineBooking",
                    ModuleScope.Organization,
                    null,
                    DateTimeOffset.UtcNow
                )
            );
            await admin.SaveChangesAsync();
        }
        var employee = await Employee(world, leader);
        var service = existingServiceId ?? (await Resources(world.Clinic)).Service;
        var day = specificDay ?? DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7);
        if (specificDay is null)
        {
            while (day.DayOfWeek != DayOfWeek.Monday)
                day = day.AddDays(1);
        }
        using var hours = await Send(
            leader,
            HttpMethod.Put,
            $"/api/practitioners/{employee.Practitioner}/availability",
            new AvailabilityDefinition(
                true,
                windows ?? [new WeeklyWindow((int)day.DayOfWeek, 9 * 60, 12 * 60)],
                [],
                0
            )
        );
        Assert.Equal(HttpStatusCode.OK, hours.StatusCode);
        var slug = "locks-" + Guid.NewGuid().ToString("N")[..8];
        using var settings = await Send(
            leader,
            HttpMethod.Put,
            "/api/online-booking/settings",
            new SaveOnlineBookingSettings(true, slug, 0, 180, [service], null, 0)
        );
        Assert.Equal(HttpStatusCode.OK, settings.StatusCode);
        var slots = await leader.GetFromJsonAsync<JsonElement[]>(
            $"/api/public/booking/{slug}/slots?serviceId={service}&date={day:yyyy-MM-dd}"
        );
        return new(
            slug,
            service,
            employee.Practitioner,
            employee.Member.Id,
            slots!.Select(x => x.GetProperty("startsAt").GetDateTimeOffset()).Order().ToArray(),
            day
        );
    }

    private static Task<OnlineBookingReceipt> RequestOnline(
        World world,
        OnlinePage page,
        DateTimeOffset start
    ) =>
        WithPortal(
            world,
            (portal, target) =>
                portal.RequestAsync(
                    target,
                    new OnlineBookingRequest(
                        page.Service,
                        page.Practitioner,
                        start.ToString("O"),
                        "Titular Fictício",
                        "918200001",
                        null,
                        true
                    ),
                    Guid.NewGuid().ToString("N"),
                    PortalOwner,
                    default
                ),
            page.Slug
        );

    private static async Task<T> WithPortal<T>(
        World world,
        Func<PublicBookingApplicationService, PublicBookingTarget, Task<T>> action,
        string slug
    )
    {
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var portal = scope.ServiceProvider.GetRequiredService<PublicBookingApplicationService>();
        return await action(portal, await portal.ResolveAsync(slug, default));
    }

    private Task<HeldAdvisoryLock> HoldClinicSchedule(Guid clinic) =>
        HoldLock(db => AvailabilityRepository.LockClinicAsync(db, clinic, default));

    private async Task<HeldAdvisoryLock> HoldLock(Func<ApplicationDbContext, Task> acquire)
    {
        var db = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(fixture.Connection).Options
        );
        await db.Database.BeginTransactionAsync();
        await acquire(db);
        return new(db);
    }

    // A third connection that holds a scheduling lock so the test decides who queues for it first.
    private sealed class HeldAdvisoryLock(ApplicationDbContext db) : IAsyncDisposable
    {
        public async Task WaitForQueued(int writers, Task writer)
        {
            for (var attempt = 0; attempt < 200; attempt++)
            {
                var queued = await db
                    .Database.SqlQuery<int>(
                        $"SELECT count(*)::int AS \"Value\" FROM pg_locks WHERE locktype = 'advisory' AND NOT granted AND database = (SELECT oid FROM pg_database WHERE datname = current_database()) AND pg_backend_pid() = ANY(pg_blocking_pids(pid))"
                    )
                    .SingleAsync();
                if (queued >= writers)
                    return;
                Assert.False(writer.IsCompleted, "The writer finished without queueing for the lock.");
                await Task.Delay(50);
            }
            Assert.Fail($"Expected {writers} writers queued for the advisory lock.");
        }

        public Task Release() => db.Database.CommitTransactionAsync();

        public ValueTask DisposeAsync() => db.DisposeAsync();
    }
}
