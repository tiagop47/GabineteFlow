using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Integrations;
using GabineteFlow.Persistence.Postgres;
using GabineteFlow.Scheduling.Availability;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

/// <summary>A suspended establishment (admin.establishments.Active = false) must answer 404 like an
/// unknown slug on every public read and booking write, while an authenticated portal customer keeps
/// only their own-data operations. Real-query coverage; the fixture clinic has no establishment row
/// until a test creates one, and a missing row means "cannot be suspended" (standalone clinic).</summary>
public sealed class SuspendedEstablishmentTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly JsonSerializerOptions ApiJson = new(JsonSerializerDefaults.Web);

    private sealed record Setup(HttpClient Staff, string Slug, Guid Service, Guid Practitioner, DateOnly Day);

    [PostgresFact]
    public async Task Suspended_establishment_is_404_publicly_and_keeps_only_portal_own_data()
    {
        var s = await ConfigureAsync(true);
        using var staff = s.Staff;
        using var visitor = await AuthenticatePortalVisitorAsync(s.Slug, PortalEmail());
        var slots = await SlotsAsync(visitor, s);
        // Slots start more often than the service lasts: pick three that do not overlap.
        var slot = slots[0];
        var secondSlot = slots.First(x => x >= slot.AddMinutes(30));
        var proposedSlot = slots.First(x => x >= secondSlot.AddMinutes(30));
        var phone = "919" + RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");

        // Portal request -> approved appointment -> submitted pre-intake, all before suspension.
        using (var created = await RequestAsync(visitor, s, slot, phone))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }

        var queued = await PendingFromAsync(staff, phone);
        var appointmentId = queued.GetProperty("id").GetGuid();
        using (
            var approved = await OnlineBookingTests.Send(
                staff,
                HttpMethod.Post,
                $"/api/online-booking/requests/{appointmentId}/approve",
                null,
                version: queued.GetProperty("version").GetInt32()
            )
        )
        {
            Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        }

        var preIntakeUrl = $"/api/patient-portal/session/{s.Slug}/requests/{appointmentId}/pre-intake";
        using (
            var saved = await OnlineBookingTests.Send(
                visitor,
                HttpMethod.Put,
                preIntakeUrl,
                new SavePortalPreIntakeRequest("Motivo", null, null, null, true, 0)
            )
        )
        {
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        }

        // A second pending request carries the proposal that must stay declinable.
        var proposalPhone = "919" + RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        using (var second = await RequestAsync(visitor, s, secondSlot, proposalPhone))
        {
            Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        }

        var proposed = await PendingFromAsync(staff, proposalPhone);
        var proposalId = proposed.GetProperty("id").GetGuid();
        using (
            var proposal = await OnlineBookingTests.Send(
                staff,
                HttpMethod.Post,
                $"/api/online-booking/requests/{proposalId}/propose",
                new { startsAt = proposedSlot.ToString("O") },
                version: proposed.GetProperty("version").GetInt32()
            )
        )
        {
            Assert.Equal(HttpStatusCode.OK, proposal.StatusCode);
            var view = await proposal.Content.ReadFromJsonAsync<JsonElement>(ApiJson);
            Assert.Equal(1, view.GetProperty("proposalVersion").GetInt32());
        }

        // Content of the establishment behind the portal session; readable only while it is active.
        var equipmentUrl = $"/api/public/patient-portal/{s.Slug}/equipment";
        using (var equipment = await visitor.GetAsync(equipmentUrl))
        {
            Assert.Equal(HttpStatusCode.OK, equipment.StatusCode);
        }

        // A second establishment of the same company stays public while the first is suspended.
        var otherClinic = await SeedSecondEstablishmentAsync();

        await SetEstablishmentActiveAsync(fixture.ClinicId, false);
        try
        {
            // Every public read and booking write answers 404 like an unknown slug.
            foreach (
                var url in new[]
                {
                    $"/api/public/booking/{s.Slug}",
                    $"/api/public/booking/{s.Slug}/home",
                    $"/api/public/booking/{s.Slug}/privacy",
                    $"/api/public/booking/{s.Slug}/equipment-availability",
                    $"/g/{s.Slug}",
                    $"/marcar/{s.Slug}",
                    equipmentUrl,
                }
            )
            {
                using var response = await visitor.GetAsync(url);
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            }

            using (
                var slotsResponse = await visitor.GetAsync(
                    $"/api/public/booking/{s.Slug}/slots?serviceId={s.Service}&date={s.Day:yyyy-MM-dd}"
                )
            )
            {
                Assert.Equal(HttpStatusCode.NotFound, slotsResponse.StatusCode);
            }

            using (var request = await RequestAsync(visitor, s, slot, "919000000"))
            {
                Assert.Equal(HttpStatusCode.NotFound, request.StatusCode);
            }

            using (
                var accept = await OnlineBookingTests.Send(
                    visitor,
                    HttpMethod.Post,
                    $"/api/patient-portal/session/{s.Slug}/requests/{proposalId}/proposal/accept",
                    new { proposalVersion = 1 }
                )
            )
            {
                Assert.Equal(HttpStatusCode.NotFound, accept.StatusCode);
            }

            using (
                var save = await OnlineBookingTests.Send(
                    visitor,
                    HttpMethod.Put,
                    preIntakeUrl,
                    new SavePortalPreIntakeRequest("Update", null, null, null, true, 1)
                )
            )
            {
                Assert.Equal(HttpStatusCode.NotFound, save.StatusCode);
            }

            // The authenticated customer keeps only their own-data operations.
            using (var session = await visitor.GetAsync($"/api/patient-portal/session/{s.Slug}"))
            {
                Assert.Equal(HttpStatusCode.OK, session.StatusCode);
            }

            using (var requests = await visitor.GetAsync($"/api/patient-portal/session/{s.Slug}/requests"))
            {
                Assert.Equal(HttpStatusCode.OK, requests.StatusCode);
                var body = await requests.Content.ReadFromJsonAsync<JsonElement>(ApiJson);
                Assert.Contains(
                    body.GetProperty("items").EnumerateArray(),
                    x => x.GetProperty("id").GetGuid() == proposalId
                );
            }

            using (var read = await visitor.GetAsync(preIntakeUrl))
            {
                Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            }

            using (
                var revoke = await OnlineBookingTests.Send(
                    visitor,
                    HttpMethod.Post,
                    preIntakeUrl + "/revoke",
                    new { version = 1 }
                )
            )
            {
                Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
            }

            using (
                var decline = await OnlineBookingTests.Send(
                    visitor,
                    HttpMethod.Post,
                    $"/api/patient-portal/session/{s.Slug}/requests/{proposalId}/proposal/decline",
                    new { proposalVersion = 1 }
                )
            )
            {
                Assert.Equal(HttpStatusCode.OK, decline.StatusCode);
            }

            // The other establishment of the company is unaffected.
            using (var otherPage = await visitor.GetAsync($"/api/public/booking/{otherClinic.Slug}"))
            {
                Assert.Equal(HttpStatusCode.OK, otherPage.StatusCode);
            }

            using (var otherHome = await visitor.GetAsync($"/api/public/booking/{otherClinic.Slug}/home"))
            {
                Assert.Equal(HttpStatusCode.OK, otherHome.StatusCode);
            }
        }
        finally
        {
            await SetEstablishmentActiveAsync(fixture.ClinicId, true);
        }

        // Reactivation restores the exact previous configuration: same slug, same booking state.
        using (var page = await visitor.GetAsync($"/api/public/booking/{s.Slug}"))
        {
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        }

        using (var equipment = await visitor.GetAsync(equipmentUrl))
        {
            Assert.Equal(HttpStatusCode.OK, equipment.StatusCode);
        }

        using (
            var slotsAfter = await visitor.GetAsync(
                $"/api/public/booking/{s.Slug}/slots?serviceId={s.Service}&date={s.Day:yyyy-MM-dd}"
            )
        )
        {
            Assert.Equal(HttpStatusCode.OK, slotsAfter.StatusCode);
        }
    }

    [PostgresFact]
    public async Task Suspension_committed_during_a_submission_never_lets_the_write_commit()
    {
        var s = await ConfigureAsync();
        using var visitor = await AuthenticatePortalVisitorAsync(s.Slug, PortalEmail());
        var slot = (await SlotsAsync(visitor, s))[0];
        var phone = "919" + RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        var key = Guid.NewGuid().ToString("N");
        var body = new OnlineBookingRequest(
            s.Service,
            s.Practitioner,
            slot.ToString("O"),
            "Paciente Corrida",
            phone,
            null,
            true
        );

        // The suspension holds FOR UPDATE on the establishment row, exactly like
        // TeamAdministrationService.UpdateEstablishmentAsync, but stays uncommitted.
        await using var admin = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
        );
        await using var suspension = await admin.Database.BeginTransactionAsync();
        var establishment = await admin
            .Establishments.Where(x => x.Id == fixture.ClinicId)
            .ForUpdate()
            .SingleAsync();
        establishment.Deactivate();
        await admin.SaveChangesAsync();

        // The request resolves while the suspension is still invisible, then blocks on FOR SHARE
        // inside the write transaction until the suspension commits.
        var submission = OnlineBookingTests.Send(
            visitor,
            HttpMethod.Post,
            $"/api/public/booking/{s.Slug}/requests",
            body,
            key
        );
        // The write must really be waiting for the suspension, otherwise a late start would also answer 404.
        await using (
            var monitor = new AdminDbContext(
                new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
            )
        )
        {
            var waiting = false;
            for (var i = 0; i < 100 && !waiting && !submission.IsCompleted; i++)
            {
                await Task.Delay(50);
                waiting = await monitor
                    .Database.SqlQuery<bool>(
                        $"SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock' AND query LIKE '%FOR SHARE%') AS \"Value\""
                    )
                    .SingleAsync();
            }

            Assert.True(waiting);
        }

        await suspension.CommitAsync();

        using var response = await submission;
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using var staff = s.Staff;
        var pending = await staff.GetFromJsonAsync<JsonElement[]>("/api/online-booking/requests");
        Assert.DoesNotContain(pending!, x => x.GetProperty("patientPhone").GetString() == phone);
    }

    [PostgresFact]
    public async Task Stored_receipt_replay_and_unreadable_state_never_fail_open()
    {
        var s = await ConfigureAsync();
        using var staff = s.Staff;
        using var visitor = await AuthenticatePortalVisitorAsync(s.Slug, PortalEmail());
        var slot = (await SlotsAsync(visitor, s))[0];
        var phone = "919" + RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        var key = Guid.NewGuid().ToString("N");
        var body = new OnlineBookingRequest(
            s.Service,
            s.Practitioner,
            slot.ToString("O"),
            "Paciente Replay",
            phone,
            null,
            true
        );
        string reference;
        using (
            var created = await OnlineBookingTests.Send(
                visitor,
                HttpMethod.Post,
                $"/api/public/booking/{s.Slug}/requests",
                body,
                key
            )
        )
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            reference = (await created.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("reference")
                .GetString()!;
        }

        // The replay hash binds the portal owner, so read it back from the stored request.
        var ownerId = await OwnerIdAsync(phone);
        await SetEstablishmentActiveAsync(fixture.ClinicId, false);
        try
        {
            // A replay of the already-stored receipt may still return it at repository level.
            await using (var scope = fixture.Factory.Services.CreateAsyncScope())
            {
                var portal = scope.ServiceProvider.GetRequiredService<PublicBookingApplicationService>();
                var target = new PublicBookingTarget(fixture.ClinicId, fixture.ClinicId);
                var receipt = await portal.RequestAsync(target, body, key, ownerId, default);
                Assert.Equal(reference, receipt.Reference);
            }
        }
        finally
        {
            await SetEstablishmentActiveAsync(fixture.ClinicId, true);
        }

        // An unreadable active state throws instead of resolving to "active".
        var directory = new DatabasePublicStoreDirectory(
            "Host=127.0.0.1;Port=1;Database=none;Username=none;Password=none;Timeout=1"
        );
        await Assert.ThrowsAnyAsync<Exception>(() => directory.IsActiveAsync(fixture.ClinicId, default));
    }

    private async Task SetEstablishmentActiveAsync(Guid clinicId, bool active)
    {
        await using var admin = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
        );
        var establishment = await admin.Establishments.SingleAsync(x => x.Id == clinicId);
        if (active)
        {
            establishment.Activate();
        }
        else
        {
            establishment.Deactivate();
        }

        await admin.SaveChangesAsync();
    }

    private async Task<(Guid SlugId, string Slug)> SeedSecondEstablishmentAsync()
    {
        var clinicId = Guid.NewGuid();
        var slug = "outra-" + Guid.NewGuid().ToString("N")[..8];
        var organization = fixture.ClinicId;
        var now = DateTimeOffset.UtcNow;
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Clinics.Add(new Clinic(clinicId, "Outra loja", "Europe/Lisbon"));
            db.ClinicOrganizations.Add(new ClinicOrganization(clinicId, organization));
            var service = new Service(clinicId, "Consulta", 30, 20);
            var settings = new OnlineBookingSettings(clinicId, slug);
            settings.Update(true, slug, 0, 180, [service.Id], null);
            var profile = new PublicProfile(clinicId);
            profile.Update(null, null, null, null, null, null, null, null, [], true, true, false, true, true);
            db.AddRange(service, settings, profile);
            await db.SaveChangesAsync();
        }

        await using (
            var admin = new AdminDbContext(
                new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
            )
        )
        {
            if (!await admin.Organizations.AnyAsync(x => x.Id == organization))
            {
                admin.Organizations.Add(
                    new Organization(organization, "Instalação de teste", null, null, now)
                );
            }

            if (await admin.Establishments.FindAsync(clinicId) is null)
            {
                admin.Establishments.Add(
                    new Establishment(clinicId, organization, "Outra loja", "Europe/Lisbon", now)
                );
            }

            await admin.SaveChangesAsync();
        }

        return (clinicId, slug);
    }

    private async Task<Setup> ConfigureAsync(bool preIntake = false)
    {
        var staff = fixture.Client();
        Assert.Equal(
            HttpStatusCode.NoContent,
            (
                await OnlineBookingTests.Send(
                    staff,
                    HttpMethod.Post,
                    "/api/auth/login",
                    new { username = "admin", password = fixture.Password }
                )
            ).StatusCode
        );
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
        using var serviceResponse = await OnlineBookingTests.Send(
            staff,
            HttpMethod.Post,
            "/api/services",
            new
            {
                name = $"Suspensão {marker}",
                durationMinutes = 30,
                price = 25,
            }
        );
        Assert.Equal(HttpStatusCode.Created, serviceResponse.StatusCode);
        var service = (await serviceResponse.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("id")
            .GetGuid();
        var day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7);
        while (day.DayOfWeek != DayOfWeek.Monday)
        {
            day = day.AddDays(1);
        }

        var practitioner = await FixtureStaffProvisioning.PractitionerAsync(fixture, $"Suspensão {marker}");
        using (
            var hours = await OnlineBookingTests.Send(
                staff,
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

        var slug = "suspenso-" + marker;
        using (
            var saved = await OnlineBookingTests.Send(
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
                    await SettingsVersionAsync(staff),
                    preIntake ? "Aviso de privacidade fictício." : null,
                    preIntake ? true : null
                )
            )
        )
        {
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        }

        // Establishment rows are what suspension flips; seed the fixture clinic as active.
        await using (
            var admin = new AdminDbContext(
                new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
            )
        )
        {
            var organization = fixture.ClinicId;
            if (!await admin.Organizations.AnyAsync(x => x.Id == organization))
            {
                admin.Organizations.Add(
                    new Organization(organization, "Instalação de teste", null, null, DateTimeOffset.UtcNow)
                );
            }

            if (await admin.Establishments.FindAsync(fixture.ClinicId) is null)
            {
                admin.Establishments.Add(
                    new Establishment(
                        fixture.ClinicId,
                        organization,
                        "Gabinete",
                        "Europe/Lisbon",
                        DateTimeOffset.UtcNow
                    )
                );
            }
            else
            {
                var existing = await admin.Establishments.FindAsync(fixture.ClinicId);
                if (existing is { Active: false })
                {
                    existing.Activate();
                }
            }

            await admin.SaveChangesAsync();
        }

        return new Setup(staff, slug, service, practitioner, day);
    }

    private static async Task<int> SettingsVersionAsync(HttpClient staff)
    {
        using var response = await staff.GetAsync("/api/online-booking/settings");
        return response.StatusCode == HttpStatusCode.NoContent
            ? 0
            : (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetInt32();
    }

    private async Task<HttpClient> AuthenticatePortalVisitorAsync(string slug, string email)
    {
        var visitor = fixture.Client();
        var token = Convert
            .ToBase64String(RandomNumberGenerator.GetBytes(32))
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var identity = scope.ServiceProvider.GetRequiredService<IPatientPortalIdentity>();
            Assert.True(await identity.IssueLinkAsync(fixture.ClinicId, email, token, default));
        }

        using var redeem = await OnlineBookingTests.Send(
            visitor,
            HttpMethod.Post,
            $"/api/patient-portal/session/{slug}/redeem",
            new { token }
        );
        Assert.Equal(HttpStatusCode.NoContent, redeem.StatusCode);
        return visitor;
    }

    private static string PortalEmail()
    {
        return $"portal-{Guid.NewGuid():N}@example.invalid";
    }

    private static async Task<List<DateTimeOffset>> SlotsAsync(HttpClient visitor, Setup s)
    {
        var items = await visitor.GetFromJsonAsync<JsonElement[]>(
            $"/api/public/booking/{s.Slug}/slots?serviceId={s.Service}&date={s.Day:yyyy-MM-dd}"
        );
        return items!
            .Where(x => x.GetProperty("practitionerId").GetGuid() == s.Practitioner)
            .Select(x => x.GetProperty("startsAt").GetDateTimeOffset())
            .Distinct()
            .Order()
            .ToList();
    }

    private static Task<HttpResponseMessage> RequestAsync(
        HttpClient visitor,
        Setup s,
        DateTimeOffset start,
        string phone
    )
    {
        return OnlineBookingTests.Send(
            visitor,
            HttpMethod.Post,
            $"/api/public/booking/{s.Slug}/requests",
            new OnlineBookingRequest(
                s.Service,
                s.Practitioner,
                start.ToString("O"),
                "Paciente Suspensão " + phone,
                phone,
                null,
                true
            ),
            Guid.NewGuid().ToString()
        );
    }

    private async Task<string> OwnerIdAsync(string phone)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db
            .Appointments.AsNoTracking()
            .Where(x =>
                x.ClinicId == fixture.ClinicId
                && x.PendingApproval
                && x.Origin == "Online"
                && x.Patient.Phone == phone
            )
            .Select(x => x.PortalRequestOwnerId!)
            .SingleAsync();
    }

    private static async Task<JsonElement> PendingFromAsync(HttpClient staff, string phone)
    {
        var pending = await staff.GetFromJsonAsync<JsonElement[]>("/api/online-booking/requests");
        return Assert.Single(pending!, r => r.GetProperty("patientPhone").GetString() == phone);
    }
}
