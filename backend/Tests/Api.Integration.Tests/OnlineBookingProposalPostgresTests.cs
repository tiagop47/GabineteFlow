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

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var portal = scope.ServiceProvider.GetRequiredService<PublicBookingApplicationService>();
        var target = await portal.ResolveAsync(s.Slug, default);

        var receipt = await portal.RequestAsync(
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
        );
        Assert.Equal(s.Slots[0], receipt.StartsAt);

        var queued = Assert.Single(
            (await staff.GetFromJsonAsync<PendingOnlineRequest[]>("/api/online-booking/requests", ApiJson))!,
            x => x.PatientPhone == "918100001"
        );
        Assert.True(queued.CanProposeInPortal);
        Assert.Equal(AppointmentProposalStatus.None, queued.ProposalStatus);
        Assert.Equal(0, queued.ProposalVersion);

        var proposalSlots = await staff.GetFromJsonAsync<PublicSlot[]>(
            $"/api/online-booking/requests/{queued.Id}/proposal-slots?date={s.Day:yyyy-MM-dd}"
        );
        Assert.NotNull(proposalSlots);
        Assert.Contains(proposalSlots, slot => slot.StartsAt == s.Slots[1]);
        Assert.Contains(proposalSlots, slot => slot.StartsAt == s.Slots[2]);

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

        var list = await portal.ListPortalRequestsAsync(target, owner, 1, default);
        var portalItem = Assert.Single(list.Items, x => x.Id == queued.Id);
        Assert.Equal(PortalBookingStatus.Proposed, portalItem.Status);
        Assert.Equal(AppointmentProposalStatus.Proposed, portalItem.ProposalStatus);
        Assert.Equal(2, portalItem.ProposalVersion);
        Assert.Equal(s.Slots[2], portalItem.ProposedStartsAt);
        Assert.Equal(s.ServiceId, portalItem.ServiceId);
        Assert.Equal(s.PractitionerId, portalItem.PractitionerId);

        await Assert.ThrowsAsync<NotFoundException>(() =>
            portal.AcceptProposalAsync(target, otherOwner, queued.Id, 2, default)
        );
        await Assert.ThrowsAsync<ConflictException>(() =>
            portal.AcceptProposalAsync(target, owner, queued.Id, 1, default)
        );

        var accepted = await portal.AcceptProposalAsync(target, owner, queued.Id, 2, default);
        Assert.Equal(PortalBookingStatus.Accepted, accepted.Status);
        Assert.Equal(AppointmentProposalStatus.Accepted, accepted.ProposalStatus);
        Assert.Equal(s.Slots[2], accepted.StartsAt);
        Assert.Equal(s.Slots[2].AddMinutes(30), accepted.EndsAt);

        var replayed = await portal.AcceptProposalAsync(target, owner, queued.Id, 2, default);
        Assert.Equal(accepted, replayed);

        await Assert.ThrowsAsync<ConflictException>(() =>
            portal.DeclineProposalAsync(target, owner, queued.Id, 2, default)
        );

        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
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

    [PostgresFact]
    public async Task Staff_closure_and_expiry_distinguish_from_owner_decline_and_create_no_outbox_messages()
    {
        var s = await ConfigureAsync();
        using var staff = s.Staff;
        const string owner = "portal-lote4-close-owner";

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var portal = scope.ServiceProvider.GetRequiredService<PublicBookingApplicationService>();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var target = await portal.ResolveAsync(s.Slug, default);

        await portal.RequestAsync(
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
            portal.DeclineProposalAsync(target, owner, first.Id, 1, default)
        );
        Assert.Empty(
            await db.Set<OutboxMessage>().AsNoTracking().Where(x => x.AppointmentId == first.Id).ToListAsync()
        );

        await portal.RequestAsync(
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
        );
        var second = Assert.Single(
            (await staff.GetFromJsonAsync<PendingOnlineRequest[]>("/api/online-booking/requests", ApiJson))!,
            x => x.PatientPhone == "918100012"
        );
        await ProposeAsync(staff, second.Id, second.Version, s.Slots[2]);
        var declined = await portal.DeclineProposalAsync(target, owner, second.Id, 1, default);
        Assert.Equal(PortalBookingStatus.Cancelled, declined.Status);
        Assert.Equal(AppointmentProposalStatus.Declined, declined.ProposalStatus);
        Assert.Equal(declined, await portal.DeclineProposalAsync(target, owner, second.Id, 1, default));
        Assert.Empty(
            await db.Set<OutboxMessage>()
                .AsNoTracking()
                .Where(x => x.AppointmentId == second.Id)
                .ToListAsync()
        );

        await portal.RequestAsync(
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
        );
        var third = Assert.Single(
            (await staff.GetFromJsonAsync<PendingOnlineRequest[]>("/api/online-booking/requests", ApiJson))!,
            x => x.PatientPhone == "918100013"
        );
        await ProposeAsync(staff, third.Id, third.Version, s.Slots[3]);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE \"Appointments\" SET \"ProposalExpiresAt\" = CURRENT_TIMESTAMP - interval '1 minute' WHERE \"Id\" = {third.Id}"
        );
        var beforeSweep = Assert.Single(
            (await portal.ListPortalRequestsAsync(target, owner, 1, default)).Items,
            x => x.Id == third.Id
        );
        Assert.Equal(PortalBookingStatus.Expired, beforeSweep.Status);
        Assert.Equal(AppointmentProposalStatus.Expired, beforeSweep.ProposalStatus);
        await Assert.ThrowsAsync<ConflictException>(() =>
            portal.AcceptProposalAsync(target, owner, third.Id, 1, default)
        );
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
            await db.Set<OutboxMessage>().AsNoTracking().Where(x => x.AppointmentId == third.Id).ToListAsync()
        );
    }

    [PostgresFact]
    public async Task Two_connection_concurrency_accept_vs_double_accept_and_competing_booking()
    {
        var s = await ConfigureAsync();
        using var staff = s.Staff;
        const string owner = "portal-lote4-race-owner";

        await using var setupScope = fixture.Factory.Services.CreateAsyncScope();
        var setupPortal = setupScope.ServiceProvider.GetRequiredService<PublicBookingApplicationService>();
        var target = await setupPortal.ResolveAsync(s.Slug, default);

        await setupPortal.RequestAsync(
            target,
            new OnlineBookingRequest(
                s.ServiceId,
                s.PractitionerId,
                s.Slots[0].ToString("O"),
                "Corrida Dupla",
                "918100021",
                null,
                true
            ),
            Guid.NewGuid().ToString("N"),
            owner,
            default
        );
        var queued = Assert.Single(
            (await staff.GetFromJsonAsync<PendingOnlineRequest[]>("/api/online-booking/requests", ApiJson))!,
            x => x.PatientPhone == "918100021"
        );
        await ProposeAsync(staff, queued.Id, queued.Version, s.Slots[1]);

        var results = await Task.WhenAll(
            RunAcceptAsync(target, owner, queued.Id, 1),
            RunAcceptAsync(target, owner, queued.Id, 1)
        );
        Assert.All(results, r => Assert.Equal(PortalBookingStatus.Accepted, r.Status));
        Assert.Equal(results[0], results[1]);

        await setupPortal.RequestAsync(
            target,
            new OnlineBookingRequest(
                s.ServiceId,
                s.PractitionerId,
                s.Slots[0].ToString("O"),
                "Corrida Vaga A",
                "918100022",
                null,
                true
            ),
            Guid.NewGuid().ToString("N"),
            owner + "-a",
            default
        );
        await setupPortal.RequestAsync(
            target,
            new OnlineBookingRequest(
                s.ServiceId,
                s.PractitionerId,
                s.Slots[0].ToString("O"),
                "Corrida Vaga B",
                "918100023",
                null,
                true
            ),
            Guid.NewGuid().ToString("N"),
            owner + "-b",
            default
        );
        var pending = await staff.GetFromJsonAsync<PendingOnlineRequest[]>(
            "/api/online-booking/requests",
            ApiJson
        );
        var reqA = Assert.Single(pending!, x => x.PatientPhone == "918100022");
        var reqB = Assert.Single(pending!, x => x.PatientPhone == "918100023");
        await ProposeAsync(staff, reqA.Id, reqA.Version, s.Slots[2]);
        await ProposeAsync(staff, reqB.Id, reqB.Version, s.Slots[2]);

        var race = await Task.WhenAll(
            TryAcceptAsync(target, owner + "-a", reqA.Id, 1),
            TryAcceptAsync(target, owner + "-b", reqB.Id, 1)
        );
        Assert.Single(race, ok => ok);
        Assert.Single(race, ok => !ok);
    }

    private async Task<PortalBookingRequest> RunAcceptAsync(
        PublicBookingTarget target,
        string owner,
        Guid id,
        int version
    )
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var portal = scope.ServiceProvider.GetRequiredService<PublicBookingApplicationService>();
        return await portal.AcceptProposalAsync(target, owner, id, version, default);
    }

    private async Task<bool> TryAcceptAsync(PublicBookingTarget target, string owner, Guid id, int version)
    {
        try
        {
            await RunAcceptAsync(target, owner, id, version);
            return true;
        }
        catch (ConflictException)
        {
            return false;
        }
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

    private async Task<Setup> ConfigureAsync()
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

        var day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7);
        while (day.DayOfWeek != DayOfWeek.Monday)
            day = day.AddDays(1);
        var practitionerId = await FixtureStaffProvisioning.PractitionerAsync(fixture, $"Lote4 {marker}");
        using (
            var hours = await OnlineBookingTests.Send(
                staff,
                HttpMethod.Put,
                $"/api/practitioners/{practitionerId}/availability",
                new AvailabilityDefinition(
                    true,
                    [new WeeklyWindow((int)day.DayOfWeek, 9 * 60, 12 * 60)],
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
