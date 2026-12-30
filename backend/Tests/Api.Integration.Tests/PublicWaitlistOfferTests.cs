using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Api.Controllers;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Security;
using GabineteFlow.Infrastructure;
using GabineteFlow.Scheduling.SmartScheduling;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using static GabineteFlow.Api.Integration.Tests.OnlineBookingTests;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class PublicWaitlistOfferTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string Root = "/api/public/waitlist-offers/";
    private const string Staff = "/api/smart-scheduling";

    [PostgresFact]
    public async Task Reception_sends_a_committed_offer_and_claim_confirms_once_without_disclosing_patient_data()
    {
        var seed = await SeedAsync();
        var delivery = new CaptureDelivery(fixture);
        using var host = fixture.Factory.WithWebHostBuilder(builder =>
            builder
                .UseSetting("AppointmentConfirmation:PublicOrigin", "https://example.test")
                .ConfigureTestServices(services =>
                    services.AddSingleton<IWaitlistOfferEmailDelivery>(delivery)
                )
        );
        using var staff = host.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        await LoginAsync(staff);
        var issued = await IssueAsync(staff, seed, sendEmail: true);
        Assert.Equal("Sent", issued.EmailDeliveryStatus);
        Assert.NotNull(issued.EmailSentAtUtc);
        Assert.Equal(issued.CreatedAtUtc.AddMinutes(120), issued.ExpiresAtUtc);
        var email = Assert.Single(delivery.Messages);
        Assert.Equal(seed.Patients[0].Email, email.RecipientEmail);
        Assert.Equal($"https://example.test/vaga/{issued.PublicToken}", email.Link.AbsoluteUri);
        Assert.Equal(seed.Vacancy.StartsAt, email.StartsAt);
        var offers = await staff.GetFromJsonAsync<WaitlistOfferSummaryView[]>(
            $"{Staff}/offers?vacancyId={seed.Vacancy.Id}"
        );
        Assert.Equal(issued, Assert.Single(offers!));
        var suggestions = await staff.GetFromJsonAsync<WaitlistSuggestion[]>(
            $"{Staff}/vacancies/{seed.Vacancy.Id}/suggestions"
        );
        var suggestion = Assert.Single(suggestions!);
        Assert.Equal(seed.Patients[0].Email, suggestion.PatientEmail);
        Assert.Equal(issued, suggestion.ActiveOffer);

        using var visitor = fixture.Client();
        var path = Root + issued.PublicToken;
        using var get = await visitor.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.True(get.Headers.CacheControl?.NoStore);
        var json = await get.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(
            new[]
            {
                "clinicName",
                "serviceName",
                "practitionerName",
                "startsAt",
                "endsAt",
                "timeZone",
                "status",
                "expiresAt",
                "slotAvailable",
                "canClaim",
                "canDecline",
                "waitlistEntryRemoved",
            }.Order(),
            json.EnumerateObject().Select(x => x.Name).Order()
        );
        var view = json.Deserialize<PublicWaitlistOfferView>(JsonSerializerOptions.Web)!;
        Assert.Equal("Pending", view.Status);
        Assert.True(view.SlotAvailable && view.CanClaim && view.CanDecline);
        Assert.Equal(issued.StartsAt, view.StartsAt);
        Assert.Equal(issued.ExpiresAtUtc, view.ExpiresAt);
        Assert.DoesNotContain(seed.Patients[0].Name, json.GetRawText());
        Assert.DoesNotContain(seed.Patients[0].Phone!, json.GetRawText());
        Assert.DoesNotContain(seed.Patients[0].Email!, json.GetRawText());

        var key = Guid.NewGuid().ToString("N");
        using var first = await Send(visitor, HttpMethod.Post, path + "/claim", null, key);
        var claimed = await ActionAsync(first, already: false, replay: false);
        Assert.Equal("Claimed", claimed.Status);
        Assert.False(claimed.CanClaim || claimed.CanDecline || claimed.SlotAvailable);
        using var retry = await Send(visitor, HttpMethod.Post, path + "/claim", null, key);
        await ActionAsync(retry, already: true, replay: true);
        var another = Guid.NewGuid().ToString("N");
        using var natural = await Send(visitor, HttpMethod.Post, path + "/claim", null, another);
        await ActionAsync(natural, already: true, replay: false);
        using var stored = await Send(visitor, HttpMethod.Post, path + "/claim", null, another);
        await ActionAsync(stored, already: true, replay: true);
        using var conflict = await Send(visitor, HttpMethod.Post, path + "/decline", null);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var clinic = fixture.ClinicId;
        var offer = await db.WaitlistOffers.SingleAsync(o => o.ClinicId == clinic && o.Id == issued.Id);
        var entry = await db.WaitlistEntries.SingleAsync(e =>
            e.ClinicId == clinic && e.Id == issued.WaitlistEntryId
        );
        Assert.Equal("Claimed", offer.Status);
        Assert.NotNull(offer.ClaimedAtUtc);
        Assert.Equal("Booked", entry.Status);
        Assert.Equal(offer.AppointmentId, entry.AppointmentId);
        var booking = await db.Appointments.SingleAsync(a =>
            a.ClinicId == clinic && a.Id == offer.AppointmentId
        );
        Assert.Equal(AppointmentStatus.Confirmed, booking.Status);
        Assert.False(booking.PendingApproval);
        Assert.Equal(entry.PatientId, booking.PatientId);
        var audit = await db
            .AuditEntries.Where(a =>
                a.ClinicId == clinic
                && a.ActorId == "public-client"
                && (a.ResourceId == entry.Id || a.ResourceId == offer.Id)
            )
            .Select(a => a.Action)
            .ToListAsync();
        Assert.Equal(new[] { "Waitlist.Booked", "WaitlistOffer.Claimed" }.Order(), audit.Order());
        Assert.True(
            await db.AuditEntries.AnyAsync(a =>
                a.ClinicId == clinic && a.ResourceId == offer.Id && a.Action == "WaitlistOffer.Created"
            )
        );
        var actor = $"public-waitlist:{offer.Id:N}:claim";
        var records = await db
            .IdempotencyRecords.Where(x => x.ClinicId == clinic && x.ActorId == actor)
            .ToListAsync();
        static string Hash(string value) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
        Assert.Equal(new[] { Hash(key), Hash(another) }.Order(), records.Select(r => r.Key).Order());
        Assert.All(
            records,
            record =>
            {
                Assert.Equal(Hash($"{offer.StartsAt.ToUnixTimeSeconds()}:claim"), record.RequestHash);
                Assert.Equal(booking.Id, record.AppointmentId);
            }
        );
    }

    [PostgresFact]
    public async Task Two_clients_racing_for_one_slot_get_one_confirmation_and_one_conflict()
    {
        var seed = await SeedAsync(count: 2);
        using var staff = fixture.Client();
        await LoginAsync(staff);
        var first = await IssueAsync(staff, seed);
        var second = await IssueAsync(staff, seed, index: 1);
        using var a = fixture.Client();
        using var b = fixture.Client();
        var results = await Task.WhenAll(
            Send(a, HttpMethod.Post, Root + first.PublicToken + "/claim", null, "one"),
            Send(b, HttpMethod.Post, Root + second.PublicToken + "/claim", null, "two")
        );
        using var success = Assert.Single(results, x => x.StatusCode == HttpStatusCode.OK);
        using var conflict = Assert.Single(results, x => x.StatusCode == HttpStatusCode.Conflict);
        var winner = await ActionAsync(success, already: false, replay: false);
        Assert.Equal("Claimed", winner.Status);
        var loser = results[0] == conflict ? first : second;
        var expired = await a.GetFromJsonAsync<PublicWaitlistOfferView>(Root + loser.PublicToken);
        Assert.Equal("Expired", expired!.Status);
        Assert.False(expired.CanClaim || expired.CanDecline);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var clinic = fixture.ClinicId;
        var bookings = await db
            .Appointments.Where(x =>
                x.ClinicId == clinic
                && x.PractitionerId == seed.Vacancy.PractitionerId
                && x.Status != AppointmentStatus.Cancelled
                && !x.PendingApproval
                && x.StartsAt < first.EndsAt
                && x.EndsAt > first.StartsAt
            )
            .ToListAsync();
        var confirmed = Assert.Single(bookings);
        Assert.Equal(AppointmentStatus.Confirmed, confirmed.Status);
        var offers = await db
            .WaitlistOffers.Where(o => o.ClinicId == clinic && o.VacancyId == seed.Vacancy.Id)
            .ToListAsync();
        Assert.Equal(confirmed.Id, Assert.Single(offers, o => o.Status == "Claimed").AppointmentId);
        Assert.Equal(loser.Id, Assert.Single(offers, o => o.Status == "Expired").Id);
        var entries = await db
            .WaitlistEntries.Where(e => e.ClinicId == clinic && e.ServiceId == first.ServiceId)
            .ToListAsync();
        Assert.Equal(confirmed.Id, Assert.Single(entries, e => e.Status == "Booked").AppointmentId);
        Assert.Equal(loser.WaitlistEntryId, Assert.Single(entries, e => e.Status == "Waiting").Id);
        Assert.False(
            await db.AuditEntries.AnyAsync(x =>
                x.ClinicId == clinic && x.ResourceId == loser.Id && x.Action == "WaitlistOffer.Claimed"
            )
        );
    }

    [PostgresFact]
    public async Task Concurrent_retries_with_the_same_key_share_one_commit_and_one_replay()
    {
        var seed = await SeedAsync();
        using var staff = fixture.Client();
        await LoginAsync(staff);
        var issued = await IssueAsync(staff, seed);
        using var first = fixture.Client();
        using var second = fixture.Client();
        var path = Root + issued.PublicToken + "/claim";
        var results = await Task.WhenAll(
            Send(first, HttpMethod.Post, path, null, "retry"),
            Send(second, HttpMethod.Post, path, null, "retry")
        );
        Assert.All(results, result => Assert.Equal(HttpStatusCode.OK, result.StatusCode));
        using var applied = Assert.Single(
            results,
            r => r.Headers.GetValues("Idempotency-Replayed").Single() == "false"
        );
        using var replayed = Assert.Single(
            results,
            r => r.Headers.GetValues("Idempotency-Replayed").Single() == "true"
        );
        Assert.Equal(await ActionAsync(applied, false, false), await ActionAsync(replayed, true, true));
    }

    [PostgresFact]
    public async Task Decline_is_idempotent_and_removing_the_entry_requires_an_explicit_choice()
    {
        var seed = await SeedAsync(count: 2);
        using var staff = fixture.Client();
        await LoginAsync(staff);
        using var visitor = fixture.Client();
        foreach (var remove in new[] { false, true })
        {
            var offer = await IssueAsync(staff, seed, index: remove ? 1 : 0);
            var path = Root + offer.PublicToken + "/decline";
            var body = new DeclineWaitlistOfferRequest(remove);
            using var first = await Send(visitor, HttpMethod.Post, path, remove ? body : null, "decline");
            var declined = await ActionAsync(first, already: false, replay: false);
            Assert.Equal("Declined", declined.Status);
            Assert.Equal(remove, declined.WaitlistEntryRemoved);
            using var retry = await Send(visitor, HttpMethod.Post, path, body, "decline");
            await ActionAsync(retry, already: true, replay: true);
            using var natural = await Send(visitor, HttpMethod.Post, path, body);
            await ActionAsync(natural, already: true, replay: false);
            using var changed = await Send(
                visitor,
                HttpMethod.Post,
                path,
                new DeclineWaitlistOfferRequest(!remove),
                "decline"
            );
            Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
            using var claim = await Send(visitor, HttpMethod.Post, Root + offer.PublicToken + "/claim", null);
            Assert.Equal(HttpStatusCode.Conflict, claim.StatusCode);

            await using var scope = fixture.Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var clinic = fixture.ClinicId;
            var entry = await db.WaitlistEntries.SingleAsync(e =>
                e.ClinicId == clinic && e.Id == offer.WaitlistEntryId
            );
            Assert.Equal(remove ? "Cancelled" : "Waiting", entry.Status);
            Assert.Null(entry.AppointmentId);
            var audit = await db
                .AuditEntries.Where(a =>
                    a.ClinicId == clinic
                    && a.ActorId == "public-client"
                    && (a.ResourceId == entry.Id || a.ResourceId == offer.Id)
                )
                .Select(a => a.Action)
                .ToListAsync();
            Assert.Single(audit, action => action == "WaitlistOffer.Declined");
            Assert.Equal(remove, audit.Contains("Waitlist.Cancelled"));
        }
    }

    [PostgresFact]
    public async Task Revoking_smart_scheduling_disables_claim_without_creating_a_booking()
    {
        var seed = await SeedAsync();
        using var staff = fixture.Client();
        await LoginAsync(staff);
        var offer = await IssueAsync(staff, seed);
        var licensed = true;
        var modules = new Mock<IOrganizationModules>(MockBehavior.Strict);
        modules
            .Setup(x =>
                x.HasModuleAsync(
                    seed.Vacancy.OrganizationId,
                    SmartSchedulingModule.Code,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(() => licensed);
        using var host = fixture.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IOrganizationModules>();
                services.AddSingleton(modules.Object);
            })
        );
        using var visitor = host.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        var path = Root + offer.PublicToken;
        var available = await visitor.GetFromJsonAsync<PublicWaitlistOfferView>(path);
        Assert.True(available!.CanClaim);

        licensed = false;
        var revoked = await visitor.GetFromJsonAsync<PublicWaitlistOfferView>(path);
        Assert.False(revoked!.CanClaim);
        Assert.True(revoked.SlotAvailable);
        using var claim = await Send(visitor, HttpMethod.Post, path + "/claim", null, "revoked");
        Assert.Equal(HttpStatusCode.Conflict, claim.StatusCode);

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.False(
            await db.Appointments.AnyAsync(a =>
                a.ClinicId == fixture.ClinicId && a.PatientId == seed.Patients[0].Id
            )
        );
    }

    [PostgresTheory]
    [InlineData("admin")]
    [InlineData("reception")]
    [InlineData("practitioner")]
    public async Task Authenticated_staff_can_use_the_public_link_without_authorizing_clinical_access(
        string username
    )
    {
        var seed = await SeedAsync(practitionerLogin: username == "practitioner" ? username : null);
        using var issuer = fixture.Client();
        await LoginAsync(issuer);
        var offer = await IssueAsync(issuer, seed);
        using var visitor = fixture.Client();
        await LoginAsync(visitor, username);
        var path = Root + offer.PublicToken;
        var view = await visitor.GetFromJsonAsync<PublicWaitlistOfferView>(path);
        Assert.True(view!.CanClaim);

        using var claim = await Send(visitor, HttpMethod.Post, path + "/claim", null, "staff-cookie");
        var claimed = await ActionAsync(claim, already: false, replay: false);
        Assert.Equal("Claimed", claimed.Status);

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var booking = await db.Appointments.SingleAsync(a =>
            a.ClinicId == fixture.ClinicId && a.PatientId == seed.Patients[0].Id
        );
        Assert.False(booking.ClinicalAccessAuthorized);
    }

    [PostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reception_closes_pending_offers_when_an_entry_is_cancelled_or_approved(bool approve)
    {
        var seed = await SeedAsync(count: 2);
        using var staff = fixture.Client();
        await LoginAsync(staff);
        var offer = await IssueAsync(staff, seed);
        var competitor = await IssueAsync(staff, seed, index: 1);
        var entry = seed.Entries[0];
        var path = $"{Staff}/waitlist/{entry.Id}";
        using var result = approve
            ? await Send(staff, HttpMethod.Post, path + "/approve", RequestFor(seed, 0, false).Selection())
            : await Send(staff, HttpMethod.Post, path + "/cancel", new { entry.Version });
        Assert.Equal(approve ? HttpStatusCode.Created : HttpStatusCode.NoContent, result.StatusCode);

        using var visitor = fixture.Client();
        var closed = await visitor.GetFromJsonAsync<PublicWaitlistOfferView>(Root + offer.PublicToken);
        Assert.Equal("Expired", closed!.Status);
        Assert.False(closed.CanClaim || closed.CanDecline);
        var other = await visitor.GetFromJsonAsync<PublicWaitlistOfferView>(Root + competitor.PublicToken);
        Assert.Equal(approve ? "Expired" : "Pending", other!.Status);
    }

    [PostgresFact]
    public async Task A_new_decline_request_can_remove_the_entry_after_an_offer_only_decline()
    {
        var seed = await SeedAsync();
        using var staff = fixture.Client();
        await LoginAsync(staff);
        var offer = await IssueAsync(staff, seed);
        using var visitor = fixture.Client();
        var path = Root + offer.PublicToken + "/decline";
        using var first = await Send(
            visitor,
            HttpMethod.Post,
            path,
            new DeclineWaitlistOfferRequest(false),
            "skip"
        );
        var declined = await ActionAsync(first, already: false, replay: false);
        Assert.Equal("Declined", declined.Status);
        Assert.False(declined.WaitlistEntryRemoved);

        var sibling = await IssueAsync(staff, seed);
        var remove = new DeclineWaitlistOfferRequest(true);
        using var second = await Send(visitor, HttpMethod.Post, path, remove, "remove");
        var removed = await ActionAsync(second, already: false, replay: false);
        Assert.True(removed.WaitlistEntryRemoved);
        var closed = await visitor.GetFromJsonAsync<PublicWaitlistOfferView>(Root + sibling.PublicToken);
        Assert.Equal("Expired", closed!.Status);
        using var retry = await Send(visitor, HttpMethod.Post, path, remove, "remove");
        await ActionAsync(retry, already: true, replay: true);

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var entry = await db.WaitlistEntries.SingleAsync(e =>
            e.ClinicId == fixture.ClinicId && e.Id == offer.WaitlistEntryId
        );
        Assert.Equal("Cancelled", entry.Status);
        Assert.Equal(
            1,
            await db.AuditEntries.CountAsync(a =>
                a.ClinicId == fixture.ClinicId && a.ResourceId == entry.Id && a.Action == "Waitlist.Cancelled"
            )
        );
    }

    [PostgresFact]
    public async Task An_expired_declined_offer_cannot_remove_a_waiting_entry()
    {
        var seed = await SeedAsync();
        var now = DateTimeOffset.UtcNow;
        var vacancy = seed.Vacancy;
        var offer = new WaitlistOffer(
            fixture.ClinicId,
            vacancy.OrganizationId,
            seed.Entries[0].Id,
            vacancy.Id,
            vacancy.ServiceId,
            vacancy.PractitionerId,
            null,
            vacancy.StartsAt,
            vacancy.EndsAt,
            now.AddHours(-2),
            now.AddMinutes(-5)
        );
        offer.Decline(now.AddHours(-1));

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.WaitlistOffers.Add(offer);
        await db.SaveChangesAsync();

        using var visitor = fixture.Client();
        using var response = await Send(
            visitor,
            HttpMethod.Post,
            Root + Sign(offer) + "/decline",
            new DeclineWaitlistOfferRequest(true),
            "expired-remove"
        );
        Assert.Equal(HttpStatusCode.Gone, response.StatusCode);
        var status = await db
            .WaitlistEntries.AsNoTracking()
            .Where(e => e.ClinicId == fixture.ClinicId && e.Id == offer.WaitlistEntryId)
            .Select(e => e.Status)
            .SingleAsync();
        Assert.Equal("Waiting", status);
    }

    [PostgresTheory]
    [InlineData("cancelled", "Cancelled")]
    [InlineData("rescheduled", "Expired")]
    [InlineData("reassigned", "Expired")]
    public async Task A_changed_appointment_invalidates_the_public_confirmation(string change, string status)
    {
        var seed = await SeedAsync();
        using var staff = fixture.Client();
        await LoginAsync(staff);
        var offer = await IssueAsync(staff, seed);
        using var visitor = fixture.Client();
        var path = Root + offer.PublicToken;
        using var claim = await Send(visitor, HttpMethod.Post, path + "/claim", null, "claim");
        await ActionAsync(claim, already: false, replay: false);
        var confirmed = await visitor.GetFromJsonAsync<PublicWaitlistOfferView>(path);
        Assert.Equal("Claimed", confirmed!.Status);

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var booking = await db.Appointments.SingleAsync(a =>
            a.ClinicId == fixture.ClinicId && a.PatientId == seed.Patients[0].Id
        );
        if (change == "cancelled")
            booking.Transition(AppointmentStatus.Cancelled, DateTimeOffset.UtcNow);
        else if (change == "reassigned")
        {
            var replacement = new Practitioner(fixture.ClinicId, "Profissional substituto");
            db.Practitioners.Add(replacement);
            booking.Reschedule(
                booking.StartsAt,
                (int)(booking.EndsAt - booking.StartsAt).TotalMinutes,
                replacement
            );
        }
        else
            booking.Reschedule(booking.StartsAt.AddHours(1), 30);
        await db.SaveChangesAsync();

        var changed = await visitor.GetFromJsonAsync<PublicWaitlistOfferView>(path);
        Assert.Equal(status, changed!.Status);
        Assert.False(changed.CanClaim || changed.CanDecline);
    }

    [PostgresFact]
    public async Task Expired_and_started_offers_are_readable_but_both_actions_are_gone()
    {
        using var client = fixture.Client();
        foreach (var started in new[] { false, true })
        {
            var seed = await SeedAsync(started: started);
            var now = DateTimeOffset.UtcNow;
            var vacancy = seed.Vacancy;
            var offer = new WaitlistOffer(
                fixture.ClinicId,
                vacancy.OrganizationId,
                seed.Entries[0].Id,
                vacancy.Id,
                vacancy.ServiceId,
                vacancy.PractitionerId,
                null,
                vacancy.StartsAt,
                vacancy.EndsAt,
                now.AddHours(-2),
                started ? vacancy.StartsAt : now.AddMinutes(-5)
            );
            await using var scope = fixture.Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.WaitlistOffers.Add(offer);
            await db.SaveChangesAsync();
            var path = Root + Sign(offer);
            var view = await client.GetFromJsonAsync<PublicWaitlistOfferView>(path);
            Assert.Equal("Expired", view!.Status);
            Assert.False(view.CanClaim || view.CanDecline);
            foreach (var action in new[] { "/claim", "/decline" })
            {
                using var gone = await Send(client, HttpMethod.Post, path + action, null, "expired");
                Assert.Equal(HttpStatusCode.Gone, gone.StatusCode);
            }
            if (!started)
            {
                using var staff = fixture.Client();
                await LoginAsync(staff);
                var replacement = await IssueAsync(staff, seed);
                Assert.NotEqual(offer.Id, replacement.Id);
                await db.Entry(offer).ReloadAsync();
                Assert.Equal("Expired", offer.Status);
            }
        }
    }

    [PostgresFact]
    public async Task Rescheduling_onto_the_slot_blocks_claim_until_it_moves_away_and_pending_requests_do_not_reserve_it()
    {
        var seed = await SeedAsync();
        using var staff = fixture.Client();
        await LoginAsync(staff);
        var offer = await IssueAsync(staff, seed);
        using var client = fixture.Client();
        var path = Root + offer.PublicToken;
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var clinic = fixture.ClinicId;
        var service = await db.Services.SingleAsync(x => x.ClinicId == clinic && x.Id == offer.ServiceId);
        var practitioner = await db.Practitioners.SingleAsync(x =>
            x.ClinicId == clinic && x.Id == offer.PractitionerId
        );
        var patient = new Patient(seed.Vacancy.OrganizationId, "Outro cliente", DateTimeOffset.UtcNow);
        var booking = Appointment.Schedule(
            clinic,
            patient,
            service,
            practitioner,
            offer.StartsAt.AddHours(1),
            null,
            null,
            null
        );
        db.AddRange(patient, booking);
        await db.SaveChangesAsync();
        booking.Reschedule(offer.StartsAt, 30);
        await db.SaveChangesAsync();
        var busy = await client.GetFromJsonAsync<PublicWaitlistOfferView>(path);
        Assert.False(busy!.SlotAvailable || busy.CanClaim);
        using var rejected = await Send(client, HttpMethod.Post, path + "/claim", null, "retry");
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        booking.Reschedule(offer.StartsAt.AddHours(1), 30);
        var pending = Appointment.Schedule(
            clinic,
            patient,
            service,
            practitioner,
            offer.StartsAt,
            null,
            null,
            null
        );
        pending.MarkOnlineRequest();
        db.Appointments.Add(pending);
        await db.SaveChangesAsync();
        var free = await client.GetFromJsonAsync<PublicWaitlistOfferView>(path);
        Assert.True(free!.SlotAvailable && free.CanClaim);
        using var success = await Send(client, HttpMethod.Post, path + "/claim", null, "retry");
        await ActionAsync(success, already: false, replay: false);
    }

    [PostgresFact]
    public async Task Reception_validates_version_and_snapshot_prevents_duplicates_caps_expiry_and_can_cancel()
    {
        var seed = await SeedAsync(noEmail: true, startsInMinutes: 45);
        using var staff = fixture.Client();
        await LoginAsync(staff);
        var request = RequestFor(seed, 0, true);
        var url = $"{Staff}/waitlist/{seed.Entries[0].Id}/offer";
        using var stale = await Send(staff, HttpMethod.Post, url, request with { Version = 100 });
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        using var changed = await Send(
            staff,
            HttpMethod.Post,
            url,
            request with
            {
                EndsAt = request.EndsAt.AddMinutes(5),
            }
        );
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        var offer = await IssueAsync(staff, seed, sendEmail: true);
        Assert.Equal(offer.StartsAt, offer.ExpiresAtUtc);
        Assert.Equal("NoEmail", offer.EmailDeliveryStatus);
        using var duplicate = await Send(staff, HttpMethod.Post, url, request);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        using var cancel = await Send(staff, HttpMethod.Post, $"{Staff}/offers/{offer.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.NoContent, cancel.StatusCode);
        var offers = await staff.GetFromJsonAsync<WaitlistOfferSummaryView[]>(
            $"{Staff}/offers?vacancyId={seed.Vacancy.Id}"
        );
        var cancelled = Assert.Single(offers!);
        Assert.Equal("Cancelled", cancelled.Status);
        Assert.Null(cancelled.PublicToken);
        using var client = fixture.Client();
        foreach (var action in new[] { "/claim", "/decline" })
        {
            using var result = await Send(client, HttpMethod.Post, Root + offer.PublicToken + action, null);
            Assert.Equal(HttpStatusCode.Conflict, result.StatusCode);
        }
        var next = await IssueAsync(staff, seed);
        Assert.Equal("NotAttempted", next.EmailDeliveryStatus);
        Assert.NotEqual(offer.Id, next.Id);
    }

    [PostgresFact]
    public async Task Failed_provider_preserves_the_committed_offer_and_a_usable_manual_link()
    {
        var seed = await SeedAsync();
        using var host = fixture.Factory.WithWebHostBuilder(builder =>
            builder
                .UseSetting("AppointmentConfirmation:PublicOrigin", "https://example.test")
                .ConfigureTestServices(services =>
                    services.AddSingleton<IWaitlistOfferEmailDelivery>(new UnavailableDelivery())
                )
        );
        using var staff = host.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        await LoginAsync(staff);
        var issued = await IssueAsync(staff, seed, sendEmail: true);
        Assert.Equal("Failed", issued.EmailDeliveryStatus);
        Assert.Null(issued.EmailSentAtUtc);
        using var visitor = fixture.Client();
        var view = await visitor.GetFromJsonAsync<PublicWaitlistOfferView>(Root + issued.PublicToken);
        Assert.True(view!.CanClaim);
    }

    private sealed class UnavailableDelivery : IWaitlistOfferEmailDelivery
    {
        public Task<bool> SendAsync(WaitlistOfferEmailRequest request, CancellationToken ct) =>
            throw new HttpRequestException();
    }

    [PostgresFact]
    public async Task Forged_links_and_missing_csrf_are_refused_and_suspension_blocks_every_public_route()
    {
        var seed = await SeedAsync();
        using var staff = fixture.Client();
        await LoginAsync(staff);
        var offer = await IssueAsync(staff, seed);
        var token = offer.PublicToken!;
        var forged = (token[0] == 'A' ? "B" : "A") + token[1..];
        using var client = fixture.Client();
        using var invalid = await client.GetAsync(Root + forged);
        Assert.Equal(HttpStatusCode.NotFound, invalid.StatusCode);
        var wrongClinic = WaitlistOfferToken.Create(
            Guid.NewGuid(),
            offer.Id,
            offer.StartsAt,
            offer.ExpiresAtUtc,
            WaitlistOfferToken.DeriveKey(
                fixture.Factory.Services.GetRequiredService<AppointmentConfirmationOptions>().SigningKey
            )
        );
        using var foreign = await client.GetAsync(Root + wrongClinic);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        foreach (var action in new[] { "/claim", "/decline" })
        {
            using var tampered = await Send(client, HttpMethod.Post, Root + forged + action, null);
            Assert.Equal(HttpStatusCode.NotFound, tampered.StatusCode);
            using var crossClinic = await Send(client, HttpMethod.Post, Root + wrongClinic + action, null);
            Assert.Equal(HttpStatusCode.NotFound, crossClinic.StatusCode);
            using var noCsrf = await client.PostAsync(Root + token + action, null);
            Assert.Equal(HttpStatusCode.BadRequest, noCsrf.StatusCode);
        }
        await using var admin = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
        );
        var id = fixture.ClinicId;
        var now = DateTimeOffset.UtcNow;
        if (!await admin.Organizations.AnyAsync(o => o.Id == id))
            admin.Organizations.Add(new Organization(id, "Instalação", null, null, now));
        var establishment = await admin.Establishments.SingleOrDefaultAsync(e => e.Id == id);
        if (establishment is null)
        {
            establishment = new Establishment(id, id, "Gabinete", "Europe/Lisbon", now);
            admin.Establishments.Add(establishment);
        }
        establishment.Deactivate();
        await admin.SaveChangesAsync();
        try
        {
            using var read = await client.GetAsync(Root + token);
            Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
            foreach (var action in new[] { "/claim", "/decline" })
            {
                using var result = await Send(client, HttpMethod.Post, Root + token + action, null);
                Assert.Equal(HttpStatusCode.NotFound, result.StatusCode);
            }
        }
        finally
        {
            establishment.Activate();
            await admin.SaveChangesAsync();
        }
    }

    [PostgresFact]
    public async Task Public_rate_limit_is_shared_across_tokens()
    {
        using var client = fixture.Client();
        for (var i = 0; i < 30; i++)
        {
            using var read = await client.GetAsync(Root + i);
            Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        }
        using var denied = await client.GetAsync(Root + "another");
        Assert.Equal(HttpStatusCode.TooManyRequests, denied.StatusCode);
    }

    [Theory]
    [InlineData("/vaga/sample", "/vaga/[REDACTED]")]
    [InlineData("/api/public/waitlist-offers/sample", "/api/public/waitlist-offers/[REDACTED]")]
    [InlineData("/api/public/waitlist-offers/sample/claim", "/api/public/waitlist-offers/[REDACTED]/claim")]
    [InlineData(
        "/API/Public/Waitlist-Offers/sample/decline",
        "/API/Public/Waitlist-Offers/[REDACTED]/decline"
    )]
    [InlineData("/confirmar/sample", "/confirmar/[REDACTED]")]
    public void Sensitive_paths_redact_only_the_token(string path, string expected)
    {
        var redactor = typeof(PublicWaitlistOfferController).Assembly.GetType(
            "GabineteFlow.Api.Middleware.ConfirmationPathRedactor",
            throwOnError: true
        )!;
        var redact = redactor.GetMethod("Redact", BindingFlags.Static | BindingFlags.NonPublic)!;
        Assert.Equal(expected, redact.Invoke(null, [path]));
    }

    private sealed class CaptureDelivery(PostgresFixture fixture) : IWaitlistOfferEmailDelivery
    {
        public List<WaitlistOfferEmailRequest> Messages { get; } = [];

        public async Task<bool> SendAsync(WaitlistOfferEmailRequest request, CancellationToken ct)
        {
            // A second connection can only observe an offer after the creation transaction commits.
            await using var scope = fixture.Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var signing = scope.ServiceProvider.GetRequiredService<AppointmentConfirmationOptions>();
            var token = request.Link.Segments[^1];
            if (
                !WaitlistOfferToken.TryValidate(
                    token,
                    WaitlistOfferToken.DeriveKey(signing.SigningKey),
                    out var payload
                )
            )
                return false;
            if (
                !await db.WaitlistOffers.AnyAsync(
                    o => o.ClinicId == request.ClinicId && o.Id == payload.OfferId,
                    ct
                )
            )
                return false;
            Messages.Add(request);
            return true;
        }
    }

    private sealed record Scenario(Appointment Vacancy, WaitlistEntry[] Entries, Patient[] Patients);

    private async Task<Scenario> SeedAsync(
        int count = 1,
        bool started = false,
        bool noEmail = false,
        int startsInMinutes = 7 * 24 * 60,
        string? practitionerLogin = null
    )
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var clinic = fixture.ClinicId;
        var organization = await db
            .ClinicOrganizations.Where(x => x.ClinicId == clinic)
            .Select(x => x.OrganizationId)
            .SingleAsync();
        var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var start = started ? now.AddMinutes(-10) : now.AddMinutes(startsInMinutes);
        var user = new AppUser
        {
            ClinicId = clinic,
            UserName = practitionerLogin ?? "waitlist-" + Guid.NewGuid().ToString("N"),
        };
        if (practitionerLogin is null)
            db.Add(user);
        else
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            Assert.True((await users.CreateAsync(user, fixture.Password)).Succeeded);
            Assert.True((await users.AddToRoleAsync(user, "Practitioner")).Succeeded);
        }
        var staff = new StaffMember(organization, user.Id, "Profissional");
        var practitioner = new Practitioner(clinic, staff.Name);
        var service = new Service(clinic, "Consulta", 30, 25);
        var previous = new Patient(organization, "Cliente anterior", now);
        var vacancy = Appointment.Schedule(clinic, previous, service, practitioner, start, null, null, null);
        vacancy.Transition(AppointmentStatus.Cancelled, now);
        db.AddRange(
            staff,
            practitioner,
            new PractitionerStaffLink(clinic, practitioner.Id, organization, staff.Id),
            service,
            previous,
            vacancy
        );
        var patients = Enumerable
            .Range(0, count)
            .Select(i => new Patient(
                organization,
                $"Cliente privado {i}",
                now,
                noEmail ? null : $"cliente{i}@example.test",
                $"91234567{i}"
            ))
            .ToArray();
        var entries = patients
            .Select(p => new WaitlistEntry(
                clinic,
                organization,
                p.Id,
                service.Id,
                practitioner.Id,
                start,
                start.AddHours(1),
                now.AddHours(-3)
            ))
            .ToArray();
        db.Patients.AddRange(patients);
        db.WaitlistEntries.AddRange(entries);
        await db.SaveChangesAsync();
        return new(vacancy, entries, patients);
    }

    private static CreateWaitlistOfferRequest RequestFor(Scenario seed, int index, bool sendEmail) =>
        new(
            seed.Vacancy.Id,
            seed.Entries[index].Version,
            seed.Vacancy.StartsAt,
            seed.Vacancy.EndsAt,
            seed.Vacancy.ServiceId,
            seed.Vacancy.PractitionerId,
            seed.Vacancy.EquipmentId,
            sendEmail
        );

    private static async Task<WaitlistOfferSummaryView> IssueAsync(
        HttpClient staff,
        Scenario seed,
        int index = 0,
        bool sendEmail = false
    )
    {
        using var response = await Send(
            staff,
            HttpMethod.Post,
            $"{Staff}/waitlist/{seed.Entries[index].Id}/offer",
            RequestFor(seed, index, sendEmail)
        );
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var offer = await response.Content.ReadFromJsonAsync<WaitlistOfferSummaryView>();
        Assert.NotNull(offer);
        Assert.Equal("Pending", offer.Status);
        Assert.False(string.IsNullOrWhiteSpace(offer.PublicToken));
        return offer;
    }

    private static async Task<PublicWaitlistOfferView> ActionAsync(
        HttpResponseMessage response,
        bool already,
        bool replay
    )
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            replay ? "true" : "false",
            Assert.Single(response.Headers.GetValues("Idempotency-Replayed"))
        );
        var result = await response.Content.ReadFromJsonAsync<PublicWaitlistOfferActionResponse>();
        Assert.NotNull(result);
        Assert.Equal(already, result.AlreadyApplied);
        return result.Offer;
    }

    private async Task LoginAsync(HttpClient client, string username = "admin")
    {
        using var login = await Send(
            client,
            HttpMethod.Post,
            "/api/auth/login",
            new { username, password = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
    }

    private string Sign(WaitlistOffer offer) =>
        WaitlistOfferToken.Create(
            offer.ClinicId,
            offer.Id,
            offer.StartsAt,
            offer.ExpiresAtUtc,
            WaitlistOfferToken.DeriveKey(
                fixture.Factory.Services.GetRequiredService<AppointmentConfirmationOptions>().SigningKey
            )
        );
}
