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

    private sealed record OnlinePage(string Slug, Guid Service, Guid Practitioner, DateTimeOffset[] Slots);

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

    private async Task<OnlinePage> PublishOnlinePage(World world, HttpClient leader)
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
        var practitioner = (await Employee(world, leader)).Practitioner;
        var service = (await Resources(world.Clinic)).Service;
        var day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7);
        while (day.DayOfWeek != DayOfWeek.Monday)
            day = day.AddDays(1);
        using var hours = await Send(
            leader,
            HttpMethod.Put,
            $"/api/practitioners/{practitioner}/availability",
            new AvailabilityDefinition(true, [new WeeklyWindow(1, 9 * 60, 12 * 60)], [], 0)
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
            practitioner,
            slots!.Select(x => x.GetProperty("startsAt").GetDateTimeOffset()).Order().ToArray()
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

    private async Task<HeldClinicSchedule> HoldClinicSchedule(Guid clinic)
    {
        var db = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(fixture.Connection).Options
        );
        await db.Database.BeginTransactionAsync();
        await AvailabilityRepository.LockClinicAsync(db, clinic, default);
        return new(db);
    }

    // A third connection that holds clinic-schedule so the test decides who queues for it first.
    private sealed class HeldClinicSchedule(ApplicationDbContext db) : IAsyncDisposable
    {
        public async Task WaitForQueued(int writers, Task writer)
        {
            for (var attempt = 0; attempt < 200; attempt++)
            {
                var queued = await db
                    .Database.SqlQuery<int>(
                        $"SELECT count(*)::int AS \"Value\" FROM pg_locks WHERE locktype = 'advisory' AND NOT granted AND database = (SELECT oid FROM pg_database WHERE datname = current_database())"
                    )
                    .SingleAsync();
                if (queued >= writers)
                    return;
                Assert.False(writer.IsCompleted, "The writer finished without queueing for the lock.");
                await Task.Delay(50);
            }
            Assert.Fail($"Expected {writers} writers queued for clinic-schedule.");
        }

        public Task Release() => db.Database.CommitTransactionAsync();

        public ValueTask DisposeAsync() => db.DisposeAsync();
    }
}
