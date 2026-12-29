using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Repositories;
using GabineteFlow.Scheduling.Availability;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class OnlineBookingProposalPostgresTests(PostgresFixture fixture)
    : IClassFixture<PostgresFixture>
{
    private static readonly JsonSerializerOptions ApiJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    private sealed record Setup(
        HttpClient Staff,
        string Slug,
        Guid ServiceId,
        Guid PractitionerId,
        DateOnly Day,
        DateTimeOffset[] Slots
    );

    [PostgresFact]
    public async Task Full_proposal_lifecycle_idempotent_replay_no_clinical_access_and_no_extra_outbox()
    {
        var s = await ConfigureAsync();
        using var staff = s.Staff;
        const string owner = "portal-lote4-owner";
        const string otherOwner = "portal-lote4-other";

        var target = await WithPortalAsync(portal => portal.ResolveAsync(s.Slug, default));

        var receipt = await WithPortalAsync(portal =>
            portal.RequestAsync(
                target,
                new OnlineBookingRequest(
                    s.ServiceId,
                    s.PractitionerId,
                    s.Slots[0].ToString("O"),
                    "Titular Fictício",
                    "918100001",
                    "titular@example.invalid",
                    true
                ),
                Guid.NewGuid().ToString("N"),
                owner,
                default
            )
        );
        Assert.Equal(s.Slots[0], receipt.StartsAt);

        var queued = Assert.Single(
            (await staff.GetFromJsonAsync<PendingOnlineRequest[]>("/api/online-booking/requests", ApiJson))!,
            x => x.PatientPhone == "918100001"
        );
        Assert.True(queued.CanProposeInPortal);
        Assert.Equal(AppointmentProposalStatus.None, queued.ProposalStatus);
        Assert.Equal(0, queued.ProposalVersion);

        var proposalSlotPath =
            $"/api/online-booking/requests/{queued.Id}/proposal-slots?date={s.Day:yyyy-MM-dd}";
        var proposalSlots = await staff.GetFromJsonAsync<PublicSlot[]>(proposalSlotPath);
        Assert.NotNull(proposalSlots);
        Assert.Contains(proposalSlots, slot => slot.StartsAt == s.Slots[1]);
        Assert.Contains(proposalSlots, slot => slot.StartsAt == s.Slots[2]);

        await using (var ownerScope = fixture.Factory.Services.CreateAsyncScope())
        {
            var ownerDb = ownerScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await ownerDb.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE \"Appointments\" SET \"PortalRequestOwnerId\" = {"   "} WHERE \"Id\" = {queued.Id}"
            );
            try
            {
                using var whitespaceResponse = await staff.GetAsync(proposalSlotPath);
                Assert.Equal(HttpStatusCode.Conflict, whitespaceResponse.StatusCode);
            }
            finally
            {
                await ownerDb.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE \"Appointments\" SET \"PortalRequestOwnerId\" = {owner} WHERE \"Id\" = {queued.Id}"
                );
            }
        }

        var firstProposal = await ProposeAsync(staff, queued.Id, queued.Version, s.Slots[1]);
        Assert.Equal(AppointmentProposalStatus.Proposed, firstProposal.ProposalStatus);
        Assert.Equal(1, firstProposal.ProposalVersion);
        Assert.Equal(s.Slots[0], firstProposal.StartsAt);
        Assert.Equal(s.Slots[1], firstProposal.ProposedStartsAt);
        Assert.NotNull(firstProposal.ProposalExpiresAt);

        var replaced = await ProposeAsync(staff, queued.Id, firstProposal.Version, s.Slots[2]);
        Assert.Equal(AppointmentProposalStatus.Proposed, replaced.ProposalStatus);
        Assert.Equal(2, replaced.ProposalVersion);
        Assert.Equal(s.Slots[2], replaced.ProposedStartsAt);

        var list = await WithPortalAsync(portal => portal.ListPortalRequestsAsync(target, owner, 1, default));
        var portalItem = Assert.Single(list.Items, x => x.Id == queued.Id);
        Assert.Equal(PortalBookingStatus.Proposed, portalItem.Status);
        Assert.Equal(AppointmentProposalStatus.Proposed, portalItem.ProposalStatus);
        Assert.Equal(2, portalItem.ProposalVersion);
        Assert.Equal(s.Slots[2], portalItem.ProposedStartsAt);
        Assert.Equal(s.ServiceId, portalItem.ServiceId);
        Assert.Equal(s.PractitionerId, portalItem.PractitionerId);

        await Assert.ThrowsAsync<NotFoundException>(() =>
            WithPortalAsync(portal => portal.AcceptProposalAsync(target, otherOwner, queued.Id, 2, default))
        );
        var superseded = await Assert.ThrowsAsync<ConflictException>(() =>
            WithPortalAsync(portal => portal.AcceptProposalAsync(target, owner, queued.Id, 1, default))
        );
        Assert.Contains("substituída", superseded.Message);

        var accepted = await WithPortalAsync(portal =>
            portal.AcceptProposalAsync(target, owner, queued.Id, 2, default)
        );
        Assert.Equal(PortalBookingStatus.Accepted, accepted.Status);
        Assert.Equal(AppointmentProposalStatus.Accepted, accepted.ProposalStatus);
        Assert.Equal(s.Slots[2], accepted.StartsAt);
        Assert.Equal(s.Slots[2].AddMinutes(30), accepted.EndsAt);

        var replayed = await WithPortalAsync(portal =>
            portal.AcceptProposalAsync(target, owner, queued.Id, 2, default)
        );
        Assert.Equal(accepted, replayed);

        await Assert.ThrowsAsync<ConflictException>(() =>
            WithPortalAsync(portal => portal.DeclineProposalAsync(target, owner, queued.Id, 2, default))
        );

        await using var verifyScope = fixture.Factory.Services.CreateAsyncScope();
        var db = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var entity = await db.Appointments.AsNoTracking().SingleAsync(x => x.Id == queued.Id);
        Assert.False(entity.PendingApproval);
        Assert.Equal(AppointmentStatus.Scheduled, entity.Status);
        Assert.False(entity.ClinicalAccessAuthorized);
        Assert.Equal("Patient", entity.ProposalActor);
        var audits = await db
            .AuditEntries.AsNoTracking()
            .Where(x => x.ResourceId == queued.Id)
            .Select(x => x.Action)
            .ToListAsync();
        Assert.Contains("Appointment.Proposed", audits);
        Assert.Contains("Appointment.ProposalReplaced", audits);
        Assert.Contains("Appointment.ProposalAccepted", audits);
        Assert.Empty(
            await db.Set<OutboxMessage>()
                .AsNoTracking()
                .Where(x => x.AppointmentId == queued.Id)
                .ToListAsync()
        );
    }

    private async Task<PendingOnlineRequest> QueueRequestAsync(
        Setup s,
        PublicBookingTarget target,
        string owner,
        string phone
    )
    {
        await WithPortalAsync(portal =>
            portal.RequestAsync(
                target,
                new OnlineBookingRequest(
                    s.ServiceId,
                    s.PractitionerId,
                    s.Slots[0].ToString("O"),
                    "Titular Fictício",
                    phone,
                    null,
                    true
                ),
                Guid.NewGuid().ToString("N"),
                owner,
                default
            )
        );
        return Assert.Single(
            (
                await s.Staff.GetFromJsonAsync<PendingOnlineRequest[]>(
                    "/api/online-booking/requests",
                    ApiJson
                )
            )!,
            x => x.PatientPhone == phone
        );
    }

    [PostgresFact]
    public async Task Missing_request_deadline_blocks_both_proposal_slots_and_proposing()
    {
        var s = await ConfigureAsync();
        using var staff = s.Staff;
        var target = await WithPortalAsync(portal => portal.ResolveAsync(s.Slug, default));
        var queued = await QueueRequestAsync(s, target, "portal-no-deadline-owner", "918100032");
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var request = db.Appointments.Where(x => x.ClinicId == target.ClinicId && x.Id == queued.Id);
        await request.ExecuteUpdateAsync(setters =>
            setters.SetProperty(x => x.OnlineRequestExpiresAt, (DateTimeOffset?)null)
        );

        using var slots = await staff.GetAsync(
            $"/api/online-booking/requests/{queued.Id}/proposal-slots?date={s.Day:yyyy-MM-dd}"
        );
        Assert.Equal(HttpStatusCode.Conflict, slots.StatusCode);
        using var proposal = await OnlineBookingTests.Send(
            staff,
            HttpMethod.Post,
            $"/api/online-booking/requests/{queued.Id}/propose",
            new ProposeOnlineRequest(s.Slots[1].ToString("O")),
            version: queued.Version
        );
        Assert.Equal(HttpStatusCode.Conflict, proposal.StatusCode);
        Assert.Equal(queued.Version, await request.Select(x => x.Version).SingleAsync());
    }

    [PostgresFact]
    public async Task Changing_service_duration_keeps_the_proposal_pending_when_the_owner_tries_to_accept()
    {
        var s = await ConfigureAsync();
        using var staff = s.Staff;
        const string owner = "portal-duration-owner";
        const string phone = "918100031";
        var target = await WithPortalAsync(portal => portal.ResolveAsync(s.Slug, default));
        var queued = await QueueRequestAsync(s, target, owner, phone);
        var proposed = await ProposeAsync(staff, queued.Id, queued.Version, s.Slots[1]);
        using var changedService = await OnlineBookingTests.Send(
            staff,
            HttpMethod.Put,
            $"/api/services/{s.ServiceId}",
            new
            {
                name = "Consulta Lote 4",
                durationMinutes = 45,
                price = 30m,
                version = 1,
            }
        );
        Assert.Equal(HttpStatusCode.OK, changedService.StatusCode);

        var conflict = await Assert.ThrowsAsync<ConflictException>(() =>
            WithPortalAsync(portal =>
                portal.AcceptProposalAsync(target, owner, queued.Id, proposed.ProposalVersion, default)
            )
        );
        Assert.Equal("A duração do serviço foi alterada. Escolha outro horário.", conflict.Message);

        var list = await WithPortalAsync(portal => portal.ListPortalRequestsAsync(target, owner, 1, default));
        var pending = Assert.Single(list.Items, x => x.Id == queued.Id);
        Assert.Equal(PortalBookingStatus.Proposed, pending.Status);
        Assert.Equal(s.Slots[0], pending.StartsAt);
        Assert.Equal(s.Slots[1], pending.ProposedStartsAt);
        Assert.Equal(proposed.ProposalVersion, pending.ProposalVersion);

        await using var verifyScope = fixture.Factory.Services.CreateAsyncScope();
        var db = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.False(
            await db.AuditEntries.AnyAsync(x =>
                x.ResourceId == queued.Id && x.Action == "Appointment.ProposalAccepted"
            )
        );
    }

    [PostgresFact]
    public async Task Staff_closure_and_expiry_distinguish_from_owner_decline_and_create_no_outbox_messages()
    {
        var s = await ConfigureAsync();
        using var staff = s.Staff;
        const string owner = "portal-lote4-close-owner";

        var target = await WithPortalAsync(portal => portal.ResolveAsync(s.Slug, default));

        await WithPortalAsync(portal =>
            portal.RequestAsync(
                target,
                new OnlineBookingRequest(
                    s.ServiceId,
                    s.PractitionerId,
                    s.Slots[0].ToString("O"),
                    "Fecho Staff",
                    "918100011",
                    null,
                    true
                ),
                Guid.NewGuid().ToString("N"),
                owner,
                default
            )
        );
        var first = Assert.Single(
            (await staff.GetFromJsonAsync<PendingOnlineRequest[]>("/api/online-booking/requests", ApiJson))!,
            x => x.PatientPhone == "918100011"
        );
        var proposed = await ProposeAsync(staff, first.Id, first.Version, s.Slots[1]);
        using (
            var cancelRes = await OnlineBookingTests.Send(
                staff,
                HttpMethod.Post,
                $"/api/appointments/{first.Id}/cancel",
                null,
                version: proposed.Version
            )
        )
            Assert.Equal(HttpStatusCode.OK, cancelRes.StatusCode);

        await Assert.ThrowsAsync<ConflictException>(() =>
            WithPortalAsync(portal => portal.DeclineProposalAsync(target, owner, first.Id, 1, default))
        );
        await using (var checkScope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = checkScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Empty(
                await db.Set<OutboxMessage>()
                    .AsNoTracking()
                    .Where(x => x.AppointmentId == first.Id)
                    .ToListAsync()
            );
        }

        await WithPortalAsync(portal =>
            portal.RequestAsync(
                target,
                new OnlineBookingRequest(
                    s.ServiceId,
                    s.PractitionerId,
                    s.Slots[0].ToString("O"),
                    "Recusa Titular",
                    "918100012",
                    null,
                    true
                ),
                Guid.NewGuid().ToString("N"),
                owner,
                default
            )
        );
        var second = Assert.Single(
            (await staff.GetFromJsonAsync<PendingOnlineRequest[]>("/api/online-booking/requests", ApiJson))!,
            x => x.PatientPhone == "918100012"
        );
        await ProposeAsync(staff, second.Id, second.Version, s.Slots[2]);
        var declined = await WithPortalAsync(portal =>
            portal.DeclineProposalAsync(target, owner, second.Id, 1, default)
        );
        Assert.Equal(PortalBookingStatus.Cancelled, declined.Status);
        Assert.Equal(AppointmentProposalStatus.Declined, declined.ProposalStatus);
        Assert.Equal(
            declined,
            await WithPortalAsync(portal => portal.DeclineProposalAsync(target, owner, second.Id, 1, default))
        );
        await using (var checkScope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = checkScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Empty(
                await db.Set<OutboxMessage>()
                    .AsNoTracking()
                    .Where(x => x.AppointmentId == second.Id)
                    .ToListAsync()
            );
        }

        await WithPortalAsync(portal =>
            portal.RequestAsync(
                target,
                new OnlineBookingRequest(
                    s.ServiceId,
                    s.PractitionerId,
                    s.Slots[0].ToString("O"),
                    "Expiração Proposta",
                    "918100013",
                    null,
                    true
                ),
                Guid.NewGuid().ToString("N"),
                owner,
                default
            )
        );
        var third = Assert.Single(
            (await staff.GetFromJsonAsync<PendingOnlineRequest[]>("/api/online-booking/requests", ApiJson))!,
            x => x.PatientPhone == "918100013"
        );
        await ProposeAsync(staff, third.Id, third.Version, s.Slots[3]);
        await using (var expireScope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = expireScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE \"Appointments\" SET \"ProposalExpiresAt\" = CURRENT_TIMESTAMP - interval '1 minute' WHERE \"Id\" = {third.Id}"
            );
        }
        var beforeSweep = Assert.Single(
            (
                await WithPortalAsync(portal => portal.ListPortalRequestsAsync(target, owner, 1, default))
            ).Items,
            x => x.Id == third.Id
        );
        Assert.Equal(PortalBookingStatus.Expired, beforeSweep.Status);
        Assert.Equal(AppointmentProposalStatus.Expired, beforeSweep.ProposalStatus);
        var expiredEx = await Assert.ThrowsAsync<ConflictException>(() =>
            WithPortalAsync(portal => portal.AcceptProposalAsync(target, owner, third.Id, 1, default))
        );
        Assert.Contains("prazo", expiredEx.Message);
        await using (var sweepScope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = sweepScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var expiredCount = await OnlineBookingRepository.ExpireAsync(
                db,
                target.ClinicId,
                DateTimeOffset.UtcNow,
                default
            );
            Assert.True(expiredCount >= 1);
            var persisted = await db.Appointments.AsNoTracking().SingleAsync(x => x.Id == third.Id);
            Assert.Equal(AppointmentProposalStatus.Expired, persisted.ProposalStatus);
            Assert.Equal(AppointmentStatus.Cancelled, persisted.Status);
            Assert.False(persisted.PendingApproval);
            Assert.Empty(
                await db.Set<OutboxMessage>()
                    .AsNoTracking()
                    .Where(x => x.AppointmentId == third.Id)
                    .ToListAsync()
            );
        }
    }

    [PostgresFact]
    public async Task Two_connection_concurrency_accept_vs_double_accept_and_competing_booking()
    {
        var s = await ConfigureAsync();
        using var staff = s.Staff;
        const string owner = "portal-lote4-race-owner";
        var distinctSlots = SelectNonOverlappingSlots(s.Slots, TimeSpan.FromMinutes(30), 5);
        var doubleInitialSlot = distinctSlots[0];
        var doubleProposedSlot = distinctSlots[1];
        var competingInitialA = distinctSlots[2];
        var competingInitialB = distinctSlots[3];
        var competingProposedSlot = distinctSlots[4];

        var target = await WithPortalAsync(portal => portal.ResolveAsync(s.Slug, default));

        await WithPortalAsync(portal =>
            portal.RequestAsync(
                target,
                new OnlineBookingRequest(
                    s.ServiceId,
                    s.PractitionerId,
                    doubleInitialSlot.ToString("O"),
                    "Corrida Dupla",
                    "918100021",
                    null,
                    true
                ),
                Guid.NewGuid().ToString("N"),
                owner,
                default
            )
        );
        var queued = Assert.Single(
            (await staff.GetFromJsonAsync<PendingOnlineRequest[]>("/api/online-booking/requests", ApiJson))!,
            x => x.PatientPhone == "918100021"
        );
        await ProposeAsync(staff, queued.Id, queued.Version, doubleProposedSlot);

        var doubleStart = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var doubleReady = new CountdownEvent(2);
        var doubleTasks = new[]
        {
            RunAcceptAtBarrierAsync(target, owner, queued.Id, 1, doubleReady, doubleStart.Task),
            RunAcceptAtBarrierAsync(target, owner, queued.Id, 1, doubleReady, doubleStart.Task),
        };
        Assert.True(doubleReady.Wait(TimeSpan.FromSeconds(10)));
        doubleStart.SetResult();
        var results = await Task.WhenAll(doubleTasks);
        Assert.All(results, r => Assert.Equal(PortalBookingStatus.Accepted, r.Status));
        Assert.Equal(results[0], results[1]);

        await using (var doubleCheckScope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = doubleCheckScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var acceptedRow = await db.Appointments.AsNoTracking().SingleAsync(x => x.Id == queued.Id);
            Assert.False(acceptedRow.PendingApproval);
            Assert.Equal(AppointmentStatus.Scheduled, acceptedRow.Status);
            Assert.Equal(AppointmentProposalStatus.Accepted, acceptedRow.ProposalStatus);
            Assert.Equal(doubleProposedSlot, acceptedRow.StartsAt);
            Assert.Equal(doubleProposedSlot.AddMinutes(30), acceptedRow.EndsAt);
            var acceptAudits = await db
                .AuditEntries.AsNoTracking()
                .CountAsync(x => x.ResourceId == queued.Id && x.Action == "Appointment.ProposalAccepted");
            Assert.Equal(1, acceptAudits);
        }

        await WithPortalAsync(portal =>
            portal.RequestAsync(
                target,
                new OnlineBookingRequest(
                    s.ServiceId,
                    s.PractitionerId,
                    competingInitialA.ToString("O"),
                    "Corrida Vaga A",
                    "918100022",
                    null,
                    true
                ),
                Guid.NewGuid().ToString("N"),
                owner + "-a",
                default
            )
        );
        await WithPortalAsync(portal =>
            portal.RequestAsync(
                target,
                new OnlineBookingRequest(
                    s.ServiceId,
                    s.PractitionerId,
                    competingInitialB.ToString("O"),
                    "Corrida Vaga B",
                    "918100023",
                    null,
                    true
                ),
                Guid.NewGuid().ToString("N"),
                owner + "-b",
                default
            )
        );
        var pending = await staff.GetFromJsonAsync<PendingOnlineRequest[]>(
            "/api/online-booking/requests",
            ApiJson
        );
        var reqA = Assert.Single(pending!, x => x.PatientPhone == "918100022");
        var reqB = Assert.Single(pending!, x => x.PatientPhone == "918100023");
        await ProposeAsync(staff, reqA.Id, reqA.Version, competingProposedSlot);
        await ProposeAsync(staff, reqB.Id, reqB.Version, competingProposedSlot);

        var raceStart = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var raceReady = new CountdownEvent(2);
        var raceTasks = new[]
        {
            TryAcceptAtBarrierAsync(target, owner + "-a", reqA.Id, 1, raceReady, raceStart.Task),
            TryAcceptAtBarrierAsync(target, owner + "-b", reqB.Id, 1, raceReady, raceStart.Task),
        };
        Assert.True(raceReady.Wait(TimeSpan.FromSeconds(10)));
        raceStart.SetResult();
        var race = await Task.WhenAll(raceTasks);
        Assert.Single(race, ok => ok);
        Assert.Single(race, ok => !ok);

        await using var raceCheckScope = fixture.Factory.Services.CreateAsyncScope();
        var raceDb = raceCheckScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var persistedPair = await raceDb
            .Appointments.AsNoTracking()
            .Where(x => x.Id == reqA.Id || x.Id == reqB.Id)
            .ToListAsync();
        Assert.Equal(2, persistedPair.Count);
        var winner = Assert.Single(persistedPair, x => !x.PendingApproval);
        Assert.Equal(AppointmentStatus.Scheduled, winner.Status);
        Assert.Equal(AppointmentProposalStatus.Accepted, winner.ProposalStatus);
        Assert.Equal(competingProposedSlot, winner.StartsAt);
        Assert.Equal(competingProposedSlot.AddMinutes(30), winner.EndsAt);
        var loser = Assert.Single(persistedPair, x => x.PendingApproval);
        Assert.Equal(AppointmentStatus.Scheduled, loser.Status);
        Assert.Equal(AppointmentProposalStatus.Proposed, loser.ProposalStatus);
        Assert.NotEqual(competingProposedSlot, loser.StartsAt);
    }

    [PostgresFact]
    public async Task Proposals_and_acceptance_reject_slots_crossing_clinic_midnight()
    {
        var day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7);
        while (day.DayOfWeek != DayOfWeek.Monday)
            day = day.AddDays(1);
        var s = await ConfigureAsync(
            day,
            [
                new WeeklyWindow((int)day.DayOfWeek, 22 * 60, 24 * 60),
                new WeeklyWindow((int)day.AddDays(1).DayOfWeek, 0, 2 * 60),
            ]
        );
        using var staff = s.Staff;
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Lisbon");
        var dayEndUtc = GabineteFlow.Domain.Rules.LocalDayStartUtc(day.AddDays(1), zone);
        var crossingStart = dayEndUtc.AddMinutes(-15); // 23:45 local, ends 00:15 next day.
        var midnightStart = dayEndUtc.AddMinutes(-30); // 23:30 local, ends exactly at 00:00.

        var target = await WithPortalAsync(portal => portal.ResolveAsync(s.Slug, default));
        var queued = await QueueRequestAsync(s, target, "portal-midnight-owner", "918100041");

        using var rejected = await OnlineBookingTests.Send(
            staff,
            HttpMethod.Post,
            $"/api/online-booking/requests/{queued.Id}/propose",
            new ProposeOnlineRequest(crossingStart.ToString("O")),
            version: queued.Version
        );
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);

        var proposed = await ProposeAsync(staff, queued.Id, queued.Version, midnightStart);
        Assert.Equal(AppointmentProposalStatus.Proposed, proposed.ProposalStatus);
        Assert.Equal(midnightStart, proposed.ProposedStartsAt);
        Assert.Equal(dayEndUtc, proposed.ProposedEndsAt);

        var seeded = await QueueRequestAsync(s, target, "portal-midnight-seeded", "918100042");
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var appointment = await db.Appointments.SingleAsync(x =>
                x.ClinicId == target.ClinicId && x.Id == seeded.Id
            );
            appointment.ProposeAlternative(
                crossingStart,
                crossingStart.AddMinutes(30),
                DateTimeOffset.UtcNow
            );
            await db.SaveChangesAsync();
        }

        await Assert.ThrowsAsync<ConflictException>(() =>
            WithPortalAsync(portal =>
                portal.AcceptProposalAsync(target, "portal-midnight-seeded", seeded.Id, 1, default)
            )
        );
        await using (var verifyScope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var persisted = await db.Appointments.AsNoTracking().SingleAsync(x => x.Id == seeded.Id);
            Assert.True(persisted.PendingApproval);
            Assert.Equal(AppointmentStatus.Scheduled, persisted.Status);
            Assert.Equal(AppointmentProposalStatus.Proposed, persisted.ProposalStatus);
        }
    }

    [PostgresFact]
    public async Task Propose_rejects_unaligned_starts_and_slots_ending_past_the_booking_window()
    {
        var s = await ConfigureAsync();
        using var staff = s.Staff;
        var target = await WithPortalAsync(portal => portal.ResolveAsync(s.Slug, default));
        var queued = await QueueRequestAsync(s, target, "portal-window-owner", "918100051");

        var unaligned = s.Slots[1].AddMinutes(7);
        using (
            var rejected = await OnlineBookingTests.Send(
                staff,
                HttpMethod.Post,
                $"/api/online-booking/requests/{queued.Id}/propose",
                new ProposeOnlineRequest(unaligned.ToString("O")),
                version: queued.Version
            )
        )
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);

        // Aligned start inside the window whose 30-minute end crosses `latest` (now + MaxDaysAhead).
        var probe = DateTimeOffset.UtcNow.AddDays(30).AddMinutes(-20);
        var floor = new DateTimeOffset(
            probe.Year,
            probe.Month,
            probe.Day,
            probe.Hour,
            probe.Minute - probe.Minute % 15,
            0,
            probe.Offset
        );
        var overflowing = floor < probe ? floor.AddMinutes(15) : floor;
        using (
            var rejectedEnd = await OnlineBookingTests.Send(
                staff,
                HttpMethod.Post,
                $"/api/online-booking/requests/{queued.Id}/propose",
                new ProposeOnlineRequest(overflowing.ToString("O")),
                version: queued.Version
            )
        )
            Assert.Equal(HttpStatusCode.Conflict, rejectedEnd.StatusCode);
    }

    private async Task<T> WithPortalAsync<T>(Func<PublicBookingApplicationService, Task<T>> action)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var portal = scope.ServiceProvider.GetRequiredService<PublicBookingApplicationService>();
        return await action(portal);
    }

    private async Task<PortalBookingRequest> RunAcceptAtBarrierAsync(
        PublicBookingTarget target,
        string owner,
        Guid id,
        int version,
        CountdownEvent ready,
        Task startGate
    )
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var portal = scope.ServiceProvider.GetRequiredService<PublicBookingApplicationService>();
        ready.Signal();
        await startGate;
        return await portal.AcceptProposalAsync(target, owner, id, version, default);
    }

    private async Task<bool> TryAcceptAtBarrierAsync(
        PublicBookingTarget target,
        string owner,
        Guid id,
        int version,
        CountdownEvent ready,
        Task startGate
    )
    {
        try
        {
            await RunAcceptAtBarrierAsync(target, owner, id, version, ready, startGate);
            return true;
        }
        catch (ConflictException)
        {
            return false;
        }
    }

    private static DateTimeOffset[] SelectNonOverlappingSlots(
        DateTimeOffset[] slots,
        TimeSpan duration,
        int count
    )
    {
        var selected = new List<DateTimeOffset>(count);
        foreach (var slot in slots.OrderBy(x => x))
        {
            if (selected.Count == 0 || slot >= selected[^1].Add(duration))
            {
                selected.Add(slot);
                if (selected.Count == count)
                    break;
            }
        }
        Assert.Equal(count, selected.Count);
        return [.. selected];
    }

    private static async Task<PendingOnlineRequest> ProposeAsync(
        HttpClient staff,
        Guid id,
        int version,
        DateTimeOffset startsAt
    )
    {
        using var res = await OnlineBookingTests.Send(
            staff,
            HttpMethod.Post,
            $"/api/online-booking/requests/{id}/propose",
            new ProposeOnlineRequest(startsAt.ToString("O")),
            version: version
        );
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<PendingOnlineRequest>(ApiJson))!;
    }

    private async Task<Setup> ConfigureAsync(
        DateOnly? specificDay = null,
        IReadOnlyList<WeeklyWindow>? windows = null
    )
    {
        var staff = fixture.Client();
        using (
            var login = await OnlineBookingTests.Send(
                staff,
                HttpMethod.Post,
                "/api/auth/login",
                new { username = "admin", password = fixture.Password }
            )
        )
            Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);

        var marker = Guid.NewGuid().ToString("N")[..8];
        using var serviceRes = await OnlineBookingTests.Send(
            staff,
            HttpMethod.Post,
            "/api/services",
            new
            {
                name = $"Consulta Lote 4 {marker}",
                durationMinutes = 30,
                price = 30m,
            }
        );
        Assert.Equal(HttpStatusCode.Created, serviceRes.StatusCode);
        var serviceId = (await serviceRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("id")
            .GetGuid();

        var day = specificDay ?? DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7);
        if (specificDay is null)
        {
            while (day.DayOfWeek != DayOfWeek.Monday)
                day = day.AddDays(1);
        }
        var practitionerId = await FixtureStaffProvisioning.PractitionerAsync(fixture, $"Lote4 {marker}");
        using (
            var hours = await OnlineBookingTests.Send(
                staff,
                HttpMethod.Put,
                $"/api/practitioners/{practitionerId}/availability",
                new AvailabilityDefinition(
                    true,
                    windows ?? [new WeeklyWindow((int)day.DayOfWeek, 9 * 60, 12 * 60)],
                    [],
                    0
                )
            )
        )
            Assert.Equal(HttpStatusCode.OK, hours.StatusCode);

        var slug = "lote4-" + marker;
        var currentSettings = await staff.GetAsync("/api/online-booking/settings");
        var settingsVersion =
            currentSettings.StatusCode == HttpStatusCode.OK
                ? (await currentSettings.Content.ReadFromJsonAsync<OnlineBookingSettingsView>())!.Version
                : 0;
        using (
            var putSettings = await OnlineBookingTests.Send(
                staff,
                HttpMethod.Put,
                "/api/online-booking/settings",
                new SaveOnlineBookingSettings(true, slug, 1, 30, [serviceId], null, settingsVersion)
            )
        )
            Assert.Equal(HttpStatusCode.OK, putSettings.StatusCode);

        using var visitor = fixture.Client();
        var slots = await visitor.GetFromJsonAsync<PublicSlot[]>(
            $"/api/public/booking/{slug}/slots?serviceId={serviceId}&practitionerId={practitionerId}&date={day:yyyy-MM-dd}"
        );
        Assert.NotNull(slots);
        Assert.True(slots.Length >= 4);
        return new(staff, slug, serviceId, practitionerId, day, slots.Select(x => x.StartsAt).ToArray());
    }
}
