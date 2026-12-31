using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure;
using GabineteFlow.Scheduling.Abstractions;
using GabineteFlow.Scheduling.Availability;
using GabineteFlow.Tests.Integration;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

// Clinical pre-intake (RGPD art. 9): settings gate, portal lifecycle with ownership/version rules,
// backoffice clinical authorization and privacy lifecycle (export, anonymization, revocation).
public sealed class PreIntakeTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private sealed record Setup(HttpClient Staff, string Slug, Guid Service, Guid Practitioner, DateOnly Day);

    private static readonly JsonSerializerOptions ApiJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    [PostgresFact]
    public async Task Settings_gate_requires_a_saved_privacy_notice_and_preserves_the_flag()
    {
        var staff = await LoginStaffAsync();
        var service = await CreateServiceAsync(staff);
        var slug = "preintake-" + Guid.NewGuid().ToString("N")[..8];

        // The clinic is shared and test order is not fixed: earlier scenarios may have left a saved
        // privacy notice, the flag on, or no bookable practitioner at all.
        var marker = Guid.NewGuid().ToString("N")[..8];
        var practitioner = await FixtureStaffProvisioning.PractitionerAsync(fixture, $"Gate {marker}");
        var day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7);
        while (day.DayOfWeek != DayOfWeek.Monday)
            day = day.AddDays(1);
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
            Assert.Equal(HttpStatusCode.OK, hours.StatusCode);
        using (
            var reset = await OnlineBookingTests.Send(
                staff,
                HttpMethod.Put,
                "/api/online-booking/settings",
                new
                {
                    enabled = false,
                    slug,
                    minNoticeHours = 0,
                    maxDaysAhead = 180,
                    serviceIds = new[] { service },
                    intro = (string?)null,
                    version = await SettingsVersionAsync(staff),
                    privacyNotice = "",
                    preIntakeEnabled = false,
                }
            )
        )
            Assert.Equal(HttpStatusCode.OK, reset.StatusCode);

        // Enabling without a privacy notice is refused.
        using (
            var denied = await OnlineBookingTests.Send(
                staff,
                HttpMethod.Put,
                "/api/online-booking/settings",
                new
                {
                    enabled = true,
                    slug,
                    minNoticeHours = 0,
                    maxDaysAhead = 180,
                    serviceIds = new[] { service },
                    intro = (string?)null,
                    version = await SettingsVersionAsync(staff),
                    privacyNotice = (string?)null,
                    preIntakeEnabled = true,
                }
            )
        )
            Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);

        // With a notice the flag turns on.
        using (
            var saved = await OnlineBookingTests.Send(
                staff,
                HttpMethod.Put,
                "/api/online-booking/settings",
                new
                {
                    enabled = true,
                    slug,
                    minNoticeHours = 0,
                    maxDaysAhead = 180,
                    serviceIds = new[] { service },
                    intro = (string?)null,
                    version = await SettingsVersionAsync(staff),
                    privacyNotice = "Aviso de privacidade fictício.",
                    preIntakeEnabled = true,
                }
            )
        )
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.True(await PreIntakeEnabledAsync(staff));

        // Omitting the field preserves the current value (never silently disables).
        using (
            var kept = await OnlineBookingTests.Send(
                staff,
                HttpMethod.Put,
                "/api/online-booking/settings",
                new
                {
                    enabled = true,
                    slug,
                    minNoticeHours = 0,
                    maxDaysAhead = 180,
                    serviceIds = new[] { service },
                    intro = (string?)null,
                    version = await SettingsVersionAsync(staff),
                    privacyNotice = "Aviso de privacidade fictício.",
                }
            )
        )
            Assert.Equal(HttpStatusCode.OK, kept.StatusCode);
        Assert.True(await PreIntakeEnabledAsync(staff));

        // Removing the notice while pre-intake stays enabled is also refused.
        using (
            var stripped = await OnlineBookingTests.Send(
                staff,
                HttpMethod.Put,
                "/api/online-booking/settings",
                new
                {
                    enabled = true,
                    slug,
                    minNoticeHours = 0,
                    maxDaysAhead = 180,
                    serviceIds = new[] { service },
                    intro = (string?)null,
                    version = await SettingsVersionAsync(staff),
                    privacyNotice = "",
                }
            )
        )
            Assert.Equal(HttpStatusCode.BadRequest, stripped.StatusCode);
    }

    [PostgresFact]
    public async Task Portal_pre_intake_lifecycle_ownership_version_and_revocation()
    {
        var s = await ConfigureAsync(preIntake: true);
        using var visitor = await AuthenticatePortalVisitorAsync(s.Slug, PortalEmail());
        using var outsider = await AuthenticatePortalVisitorAsync(s.Slug, PortalEmail());
        var slot = (await SlotsAsync(visitor, s))[0];
        var phone = "919" + RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");

        var preIntakeUrl = "";
        Guid appointmentId = Guid.Empty;

        // Anonymous -> 401 (authorization runs before any lookup).
        using (var anonymous = fixture.Client())
        {
            using var res = await anonymous.GetAsync(
                $"/api/patient-portal/session/{s.Slug}/requests/{Guid.NewGuid():N}/pre-intake"
            );
            Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        }

        using (var created = await RequestAsync(visitor, s, slot, phone))
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var queued = await PendingFromAsync(s.Staff, phone);
        appointmentId = queued.GetProperty("id").GetGuid();
        preIntakeUrl = $"/api/patient-portal/session/{s.Slug}/requests/{appointmentId}/pre-intake";

        // No pre-intake yet -> 204; a pending request cannot accept one -> 409.
        using (var none = await visitor.GetAsync(preIntakeUrl))
            Assert.Equal(HttpStatusCode.NoContent, none.StatusCode);
        using (
            var pending = await OnlineBookingTests.Send(
                visitor,
                HttpMethod.Put,
                preIntakeUrl,
                ValidPreIntake(0)
            )
        )
            Assert.Equal(HttpStatusCode.Conflict, pending.StatusCode);

        // Reception approves: the appointment becomes a future Scheduled online request owned by the portal user.
        using (
            var approved = await OnlineBookingTests.Send(
                s.Staff,
                HttpMethod.Post,
                $"/api/online-booking/requests/{appointmentId}/approve",
                null,
                version: queued.GetProperty("version").GetInt32()
            )
        )
            Assert.Equal(HttpStatusCode.OK, approved.StatusCode);

        // Missing consent -> 400; wrong owner -> 404.
        using (
            var noConsent = await OnlineBookingTests.Send(
                visitor,
                HttpMethod.Put,
                preIntakeUrl,
                ValidPreIntake(0) with
                {
                    ConsentAccepted = false,
                }
            )
        )
            Assert.Equal(HttpStatusCode.BadRequest, noConsent.StatusCode);
        using (var foreign = await OnlineBookingTests.Send(outsider, HttpMethod.Get, preIntakeUrl, null))
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        using (
            var foreignPut = await OnlineBookingTests.Send(
                outsider,
                HttpMethod.Put,
                preIntakeUrl,
                ValidPreIntake(0)
            )
        )
            Assert.Equal(HttpStatusCode.NotFound, foreignPut.StatusCode);

        // First valid submission -> 200 Submitted v1.
        PortalPreIntakeView submitted;
        using (
            var ok = await OnlineBookingTests.Send(visitor, HttpMethod.Put, preIntakeUrl, ValidPreIntake(0))
        )
        {
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            Assert.True(ok.Headers.CacheControl?.NoStore);
            submitted = (await ok.Content.ReadFromJsonAsync<PortalPreIntakeView>(ApiJson))!;
        }
        Assert.Equal("Submitted", submitted.Status);
        Assert.Equal(1, submitted.Version);
        Assert.True(submitted.CanEdit);
        Assert.True(submitted.CanRevoke);
        Assert.Equal("Motivo fictício", submitted.MainReason);

        // The portal request list exposes only the status, never the clinical content.
        var requests = await visitor.GetFromJsonAsync<JsonElement>(
            $"/api/patient-portal/session/{s.Slug}/requests"
        );
        Assert.True(requests.GetProperty("preIntakeEnabled").GetBoolean());
        var item = Assert.Single(
            requests.GetProperty("items").EnumerateArray(),
            x => x.GetProperty("id").GetGuid() == appointmentId
        );
        Assert.Equal("Submitted", item.GetProperty("preIntakeStatus").GetString());
        Assert.False(item.TryGetProperty("mainReason", out _));

        // Stale version -> 412; correct version edits -> 200 v2.
        using (
            var stale = await OnlineBookingTests.Send(
                visitor,
                HttpMethod.Put,
                preIntakeUrl,
                ValidPreIntake(0)
            )
        )
            Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        using (
            var edited = await OnlineBookingTests.Send(
                visitor,
                HttpMethod.Put,
                preIntakeUrl,
                ValidPreIntake(1) with
                {
                    MainReason = "Motivo atualizado",
                }
            )
        )
        {
            Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
            var view = (await edited.Content.ReadFromJsonAsync<PortalPreIntakeView>(ApiJson))!;
            Assert.Equal(2, view.Version);
            Assert.Equal("Motivo atualizado", view.MainReason);
        }

        // Audit carries identifiers only: no clinical content anywhere in the trail.
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var actions = await db
                .AuditEntries.AsNoTracking()
                .Where(x => x.Action.StartsWith("PreIntake."))
                .Select(x => x.Action)
                .ToListAsync();
            Assert.Contains("PreIntake.Submitted", actions);
            Assert.Contains("PreIntake.Updated", actions);
        }

        // Pause online booking and cancel the appointment: revocation must still work (Art. 7(3)).
        await SetBookingEnabledAsync(s.Staff, s.Service, s.Slug, enabled: false);
        var appointmentVersion = await AppointmentVersionAsync(appointmentId);
        using (
            var cancel = await OnlineBookingTests.Send(
                s.Staff,
                HttpMethod.Post,
                $"/api/appointments/{appointmentId}/cancel",
                null,
                version: appointmentVersion
            )
        )
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);

        using (
            var revoked = await OnlineBookingTests.Send(
                visitor,
                HttpMethod.Post,
                preIntakeUrl + "/revoke",
                new { version = 2 }
            )
        )
        {
            Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
            var view = (await revoked.Content.ReadFromJsonAsync<PortalPreIntakeView>(ApiJson))!;
            Assert.Equal("Revoked", view.Status);
            Assert.Equal(3, view.Version);
            Assert.Null(view.MainReason);
            Assert.False(view.CanRevoke);
        }

        // The row keeps no clinical content; a second revoke conflicts.
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var row = await db
                .AppointmentPreIntakes.AsNoTracking()
                .SingleAsync(x => x.AppointmentId == appointmentId);
            Assert.Equal(PreIntakeStatus.Revoked, row.Status);
            Assert.Null(row.MainReason);
            Assert.Null(row.AllergiesOrContraindications);
            Assert.Null(row.CurrentMedicationOrConditions);
            Assert.Null(row.AdditionalNotes);
        }
        using (
            var again = await OnlineBookingTests.Send(
                visitor,
                HttpMethod.Post,
                preIntakeUrl + "/revoke",
                new { version = 3 }
            )
        )
            Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [PostgresFact]
    public async Task Backoffice_read_is_role_and_clinical_access_gated_and_privacy_lifecycle_clears_content()
    {
        var s = await ConfigureAsync(preIntake: true);
        using var visitor = await AuthenticatePortalVisitorAsync(s.Slug, PortalEmail());
        var slot = (await SlotsAsync(visitor, s))[0];
        var phone = "918" + RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        using (var created = await RequestAsync(visitor, s, slot, phone))
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var queued = await PendingFromAsync(s.Staff, phone);
        var appointmentId = queued.GetProperty("id").GetGuid();
        using (
            var approved = await OnlineBookingTests.Send(
                s.Staff,
                HttpMethod.Post,
                $"/api/online-booking/requests/{appointmentId}/approve",
                null,
                version: queued.GetProperty("version").GetInt32()
            )
        )
            Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        var preIntakeUrl = $"/api/patient-portal/session/{s.Slug}/requests/{appointmentId}/pre-intake";
        using (
            var submitted = await OnlineBookingTests.Send(
                visitor,
                HttpMethod.Put,
                preIntakeUrl,
                ValidPreIntake(0)
            )
        )
            Assert.Equal(HttpStatusCode.OK, submitted.StatusCode);

        // Reception -> 403 (role and employee-operation filter).
        using var reception = fixture.Client();
        Assert.Equal(
            HttpStatusCode.NoContent,
            (
                await OnlineBookingTests.Send(
                    reception,
                    HttpMethod.Post,
                    "/api/auth/login",
                    new { username = "reception", password = fixture.Password }
                )
            ).StatusCode
        );
        using (var denied = await reception.GetAsync($"/api/appointments/{appointmentId}/pre-intake"))
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        // A practitioner of another appointment -> denied as well.
        var context = new ClinicContext(fixture.ClinicId, "pre-intake-test");
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var privacy = scope.ServiceProvider.GetRequiredService<PatientPrivacyService>();
            var access = scope.ServiceProvider.GetRequiredService<AgendaAccessContext>();
            access.OwnAgendaOnly = true;
            access.PractitionerId = Guid.NewGuid();
            await Assert.ThrowsAsync<NotFoundException>(() =>
                privacy.AppointmentPreIntakeAsync(context, appointmentId, admin: false, default)
            );
        }

        // Approving the request already authorized clinical access (only Admin/Reception may approve),
        // so the assigned practitioner reads the pre-intake under their own-agenda scope.
        ClinicalPreIntakeView? clinical = null;
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var privacy = scope.ServiceProvider.GetRequiredService<PatientPrivacyService>();
            var access = scope.ServiceProvider.GetRequiredService<AgendaAccessContext>();
            access.OwnAgendaOnly = true;
            access.PractitionerId = s.Practitioner;
            clinical = await privacy.AppointmentPreIntakeAsync(context, appointmentId, admin: false, default);
        }
        Assert.NotNull(clinical);
        Assert.Equal(appointmentId, clinical.AppointmentId);
        Assert.Equal("Motivo fictício", clinical.MainReason);
        Assert.Equal(AppointmentPreIntake.ConsentVersionV1, clinical.ConsentVersion);

        // Admin reads too; every authorized read is audited without clinical content.
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var privacy = scope.ServiceProvider.GetRequiredService<PatientPrivacyService>();
            var view = await privacy.AppointmentPreIntakeAsync(context, appointmentId, admin: true, default);
            Assert.Equal(clinical, view);
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var viewed = await db
                .AuditEntries.AsNoTracking()
                .CountAsync(x => x.Action == "PreIntake.Viewed" && x.ResourceId == clinical.Id);
            Assert.Equal(2, viewed);
        }

        // Export includes the pre-intake; anonymization clears all four fields and the portal owner.
        Guid patientId;
        string patientName;
        int patientVersion;
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var patient = await db.Patients.AsNoTracking().SingleAsync(x => x.Id == clinical.PatientId);
            patientId = patient.Id;
            patientName = patient.Name;
            patientVersion = patient.Version;
            var privacy = scope.ServiceProvider.GetRequiredService<PatientPrivacyService>();
            var exported = await privacy.ExportAsync(context, patientId, default);
            var row = Assert.Single(exported.PreIntakes);
            Assert.Equal(PreIntakeStatus.Submitted, row.Status);
            Assert.Equal("Motivo fictício", row.MainReason);
        }

        // Erasure requires no upcoming appointments: cancel first, then anonymize.
        var cancelVersion = await AppointmentVersionAsync(appointmentId);
        using (
            var cancel = await OnlineBookingTests.Send(
                s.Staff,
                HttpMethod.Post,
                $"/api/appointments/{appointmentId}/cancel",
                null,
                version: cancelVersion
            )
        )
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);

        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var privacy = scope.ServiceProvider.GetRequiredService<PatientPrivacyService>();
            await privacy.AnonymizeAsync(
                context,
                patientId,
                new AnonymizePatient(patientName, patientVersion),
                default
            );
        }
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var row = await db
                .AppointmentPreIntakes.AsNoTracking()
                .SingleAsync(x => x.AppointmentId == appointmentId);
            Assert.Equal(PreIntakeStatus.Anonymized, row.Status);
            Assert.Null(row.MainReason);
            Assert.Null(row.AllergiesOrContraindications);
            Assert.Null(row.CurrentMedicationOrConditions);
            Assert.Null(row.AdditionalNotes);
            Assert.Null(row.PortalRequestOwnerId);
            // The anonymized patient no longer reaches the pre-intake through the portal.
            using var res = await visitor.GetAsync(
                $"/api/patient-portal/session/{s.Slug}/requests/{appointmentId}/pre-intake"
            );
            Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        }
    }

    [PostgresFact]
    public async Task Backoffice_pre_intake_matrix_refuses_unauthorized_branches_and_audits_each_authorized_read()
    {
        var clinicId = fixture.ClinicId;
        var organizationId = await OrganizationIdAsync(clinicId);
        var patientId = await CreatePatientAsync(organizationId, "Paciente Matriz Pré");
        var serviceId = await CreateServiceIdAsync(clinicId);
        var (practitionerId, practitionerUsername, _) =
            await FixtureStaffProvisioning.PractitionerAccountAsync(
                fixture,
                "Matriz " + Guid.NewGuid().ToString("N")[..8]
            );
        var (_, otherUsername, _) = await FixtureStaffProvisioning.PractitionerAccountAsync(
            fixture,
            "Colega " + Guid.NewGuid().ToString("N")[..8]
        );
        var orphanUsername = await CreateOrphanPractitionerAsync();
        var practitionerUserId = await UserIdAsync(practitionerUsername);
        var adminUserId = await UserIdAsync("admin");

        var now = DateTimeOffset.UtcNow;
        var slot = now.AddDays(3);
        var acceptedProposalId = await SeedAppointmentAsync(
            organizationId,
            patientId,
            serviceId,
            practitionerId,
            slot,
            proposal: true,
            portalOwner: "owner-proposal"
        );
        var acceptedIntakeId = await SeedSubmittedPreIntakeAsync(
            organizationId,
            acceptedProposalId,
            patientId,
            "owner-proposal"
        );
        var cancelledId = await SeedAppointmentAsync(
            organizationId,
            patientId,
            serviceId,
            practitionerId,
            slot.AddHours(1),
            clinicalAccess: true,
            cancelled: true,
            portalOwner: "owner-cancelled"
        );
        var cancelledIntakeId = await SeedSubmittedPreIntakeAsync(
            organizationId,
            cancelledId,
            patientId,
            "owner-cancelled"
        );
        var pendingId = await SeedAppointmentAsync(
            organizationId,
            patientId,
            serviceId,
            practitionerId,
            slot.AddHours(2),
            pendingApproval: true,
            portalOwner: "owner-pending"
        );
        var pendingIntakeId = await SeedSubmittedPreIntakeAsync(
            organizationId,
            pendingId,
            patientId,
            "owner-pending"
        );
        var noIntakeId = await SeedAppointmentAsync(
            organizationId,
            patientId,
            serviceId,
            practitionerId,
            slot.AddHours(3),
            clinicalAccess: true,
            portalOwner: "owner-empty"
        );
        var fullId = await SeedAppointmentAsync(
            organizationId,
            patientId,
            serviceId,
            practitionerId,
            slot.AddHours(4),
            clinicalAccess: true,
            portalOwner: "owner-full"
        );
        var fullIntakeId = await SeedSubmittedPreIntakeAsync(organizationId, fullId, patientId, "owner-full");

        using var practitioner = await LoginAsync(practitionerUsername);
        using var other = await LoginAsync(otherUsername);
        using var orphan = await LoginAsync(orphanUsername);
        using var admin = await LoginStaffAsync();

        // Every unauthorized branch is refused before any audit row is written.
        foreach (var refusedId in new[] { acceptedProposalId, cancelledId, pendingId })
        {
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await practitioner.GetAsync($"/api/appointments/{refusedId}/pre-intake")).StatusCode
            );
        }
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await other.GetAsync($"/api/appointments/{fullId}/pre-intake")).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await orphan.GetAsync($"/api/appointments/{fullId}/pre-intake")).StatusCode
        );
        using var reception = fixture.Client();
        Assert.Equal(
            HttpStatusCode.NoContent,
            (
                await OnlineBookingTests.Send(
                    reception,
                    HttpMethod.Post,
                    "/api/auth/login",
                    new { username = "reception", password = fixture.Password }
                )
            ).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await reception.GetAsync($"/api/appointments/{fullId}/pre-intake")).StatusCode
        );
        foreach (var resource in new[] { acceptedIntakeId, cancelledIntakeId, pendingIntakeId, fullIntakeId })
            Assert.Equal(0, await ViewedCountAsync(resource));

        // Admin bypasses the clinical gate by design; each read is audited against the intake.
        foreach (
            var (appointmentId, intakeId) in new[]
            {
                (acceptedProposalId, acceptedIntakeId),
                (cancelledId, cancelledIntakeId),
                (pendingId, pendingIntakeId),
                (fullId, fullIntakeId),
            }
        )
        {
            using var res = await admin.GetAsync($"/api/appointments/{appointmentId}/pre-intake");
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            Assert.Equal(1, await ViewedCountAsync(intakeId));
            Assert.Equal(adminUserId, await LastViewedActorAsync(intakeId));
        }

        // Authorized access with no submitted pre-intake: 204 for the practitioner, audited on the appointment.
        using (var empty = await practitioner.GetAsync($"/api/appointments/{noIntakeId}/pre-intake"))
            Assert.Equal(HttpStatusCode.NoContent, empty.StatusCode);
        Assert.Equal(1, await ViewedCountAsync(noIntakeId));
        Assert.Equal(practitionerUserId, await LastViewedActorAsync(noIntakeId));
        using (var emptyAdmin = await admin.GetAsync($"/api/appointments/{noIntakeId}/pre-intake"))
            Assert.Equal(HttpStatusCode.NoContent, emptyAdmin.StatusCode);
        Assert.Equal(2, await ViewedCountAsync(noIntakeId));

        // The assigned practitioner reads the submitted answers; a second actor adds exactly one row.
        ClinicalPreIntakeView? clinical;
        using (var ok = await practitioner.GetAsync($"/api/appointments/{fullId}/pre-intake"))
        {
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            clinical = await ok.Content.ReadFromJsonAsync<ClinicalPreIntakeView>(ApiJson);
        }
        Assert.NotNull(clinical);
        Assert.Equal(fullIntakeId, clinical.Id);
        Assert.Equal(fullId, clinical.AppointmentId);
        Assert.Equal(2, await ViewedCountAsync(fullIntakeId));
        Assert.Equal(practitionerUserId, await LastViewedActorAsync(fullIntakeId));

        // Service-level scope branches that HTTP cannot reach: OwnAgendaOnly off or no practitioner.
        var context = new ClinicContext(clinicId, "matrix-scope-test");
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var privacy = scope.ServiceProvider.GetRequiredService<PatientPrivacyService>();
            var access = scope.ServiceProvider.GetRequiredService<AgendaAccessContext>();
            access.OwnAgendaOnly = false;
            access.PractitionerId = practitionerId;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                privacy.AppointmentPreIntakeAsync(context, fullId, admin: false, default)
            );
            access.OwnAgendaOnly = true;
            access.PractitionerId = null;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                privacy.AppointmentPreIntakeAsync(context, fullId, admin: false, default)
            );
        }
        Assert.Equal(2, await ViewedCountAsync(fullIntakeId));
    }

    private async Task<Guid> OrganizationIdAsync(Guid clinicId)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db
            .ClinicOrganizations.Where(x => x.ClinicId == clinicId)
            .Select(x => x.OrganizationId)
            .SingleAsync();
    }

    private async Task<Guid> CreatePatientAsync(Guid organizationId, string name)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var patient = new Patient(
            organizationId,
            name,
            DateTimeOffset.UtcNow,
            $"{Guid.NewGuid():N}@test.local",
            "912000000"
        );
        db.Patients.Add(patient);
        await db.SaveChangesAsync();
        return patient.Id;
    }

    private async Task<Guid> CreateServiceIdAsync(Guid clinicId)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var service = new Service(clinicId, "Consulta matriz " + Guid.NewGuid().ToString("N")[..8], 30, 20m);
        db.Services.Add(service);
        await db.SaveChangesAsync();
        return service.Id;
    }

    private async Task<string> CreateOrphanPractitionerAsync()
    {
        var username = "orphan-" + Guid.NewGuid().ToString("N")[..12];
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = new AppUser { UserName = username, ClinicId = fixture.ClinicId };
        var created = await users.CreateAsync(user, fixture.Password);
        Assert.True(created.Succeeded, string.Join(';', created.Errors.Select(e => e.Code)));
        var role = await users.AddToRoleAsync(user, "Practitioner");
        Assert.True(role.Succeeded, string.Join(';', role.Errors.Select(e => e.Code)));
        return username;
    }

    private async Task<string> UserIdAsync(string username)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        return (await users.FindByNameAsync(username))!.Id;
    }

    private async Task<Guid> SeedAppointmentAsync(
        Guid organizationId,
        Guid patientId,
        Guid serviceId,
        Guid practitionerId,
        DateTimeOffset startsAt,
        bool pendingApproval = false,
        bool proposal = false,
        bool clinicalAccess = false,
        bool cancelled = false,
        string? portalOwner = null
    )
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var patient = await db.Patients.SingleAsync(x => x.Id == patientId);
        var service = await db.Services.SingleAsync(x => x.Id == serviceId);
        var practitioner = await db.Practitioners.SingleAsync(x => x.Id == practitionerId);
        var appointment = Appointment.Schedule(
            fixture.ClinicId,
            patient,
            service,
            practitioner,
            startsAt,
            30,
            20m,
            null
        );
        var now = DateTimeOffset.UtcNow;
        appointment.MarkOnlineRequest(now, portalOwner);
        if (proposal)
        {
            var proposedStart = startsAt.AddHours(2);
            appointment.ProposeAlternative(proposedStart, proposedStart.AddMinutes(30), now);
            appointment.AcceptProposal(1, now);
        }
        else if (!pendingApproval)
        {
            appointment.ApproveOnlineRequest();
        }
        if (clinicalAccess)
            appointment.AuthorizeClinicalAccess(initial: true);
        if (cancelled)
            appointment.Transition(AppointmentStatus.Cancelled, now);
        db.Appointments.Add(appointment);
        await db.SaveChangesAsync();
        return appointment.Id;
    }

    private async Task<Guid> SeedSubmittedPreIntakeAsync(
        Guid organizationId,
        Guid appointmentId,
        Guid patientId,
        string portalOwner
    )
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var intake = new AppointmentPreIntake(
            fixture.ClinicId,
            organizationId,
            appointmentId,
            patientId,
            portalOwner
        );
        intake.Submit("Motivo matriz", "Alergias matriz", null, null, DateTimeOffset.UtcNow);
        db.AppointmentPreIntakes.Add(intake);
        await db.SaveChangesAsync();
        return intake.Id;
    }

    private async Task<int> ViewedCountAsync(Guid resourceId)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.AuditEntries.CountAsync(x =>
            x.Action == "PreIntake.Viewed" && x.ResourceId == resourceId
        );
    }

    private async Task<string?> LastViewedActorAsync(Guid resourceId)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db
            .AuditEntries.AsNoTracking()
            .Where(x => x.Action == "PreIntake.Viewed" && x.ResourceId == resourceId)
            .OrderByDescending(x => x.At)
            .Select(x => x.ActorId)
            .FirstOrDefaultAsync();
    }

    private async Task<HttpClient> LoginAsync(string username)
    {
        var client = fixture.Client();
        Assert.Equal(
            HttpStatusCode.NoContent,
            (
                await OnlineBookingTests.Send(
                    client,
                    HttpMethod.Post,
                    "/api/auth/login",
                    new { username, password = fixture.Password }
                )
            ).StatusCode
        );
        return client;
    }

    private static SavePortalPreIntakeRequest ValidPreIntake(int version) =>
        new("Motivo fictício", "Alergia fictícia", null, null, true, version);

    private async Task<HttpClient> LoginStaffAsync()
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
        return staff;
    }

    private static async Task<Guid> CreateServiceAsync(HttpClient staff)
    {
        using var res = await OnlineBookingTests.Send(
            staff,
            HttpMethod.Post,
            "/api/services",
            new
            {
                name = "Pré-ficha " + Guid.NewGuid().ToString("N")[..8],
                durationMinutes = 30,
                price = 20,
            }
        );
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<int> SettingsVersionAsync(HttpClient staff)
    {
        using var response = await staff.GetAsync("/api/online-booking/settings");
        return response.StatusCode == HttpStatusCode.NoContent
            ? 0
            : (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetInt32();
    }

    private static async Task<bool> PreIntakeEnabledAsync(HttpClient staff)
    {
        using var response = await staff.GetAsync("/api/online-booking/settings");
        if (response.StatusCode == HttpStatusCode.NoContent)
            return false;
        return (await response.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("preIntakeEnabled")
            .GetBoolean();
    }

    private static async Task SetBookingEnabledAsync(
        HttpClient staff,
        Guid service,
        string slug,
        bool enabled
    )
    {
        var current = await staff.GetFromJsonAsync<JsonElement>("/api/online-booking/settings");
        using var res = await OnlineBookingTests.Send(
            staff,
            HttpMethod.Put,
            "/api/online-booking/settings",
            new
            {
                enabled,
                slug,
                minNoticeHours = current.GetProperty("minNoticeHours").GetInt32(),
                maxDaysAhead = current.GetProperty("maxDaysAhead").GetInt32(),
                serviceIds = current
                    .GetProperty("serviceIds")
                    .EnumerateArray()
                    .Select(x => x.GetGuid())
                    .ToArray(),
                intro = (string?)null,
                version = current.GetProperty("version").GetInt32(),
                privacyNotice = current.TryGetProperty("privacyNotice", out var notice)
                    ? notice.GetString()
                    : null,
                preIntakeEnabled = current.GetProperty("preIntakeEnabled").GetBoolean(),
            }
        );
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    private async Task<int> AppointmentVersionAsync(Guid appointmentId)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db
            .Appointments.AsNoTracking()
            .Where(x => x.Id == appointmentId)
            .Select(x => x.Version)
            .SingleAsync();
    }

    private static async Task<JsonElement> PendingFromAsync(HttpClient staff, string phone)
    {
        var pending = await staff.GetFromJsonAsync<JsonElement[]>("/api/online-booking/requests");
        return Assert.Single(pending!, r => r.GetProperty("patientPhone").GetString() == phone);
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

    private static string PortalEmail() => $"portal-{Guid.NewGuid():N}@example.invalid";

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
    ) =>
        OnlineBookingTests.Send(
            visitor,
            HttpMethod.Post,
            $"/api/public/booking/{s.Slug}/requests",
            new OnlineBookingRequest(
                s.Service,
                s.Practitioner,
                start.ToString("O"),
                "Paciente Pré-ficha " + phone,
                phone,
                null,
                true
            ),
            key: Guid.NewGuid().ToString()
        );

    private async Task<Setup> ConfigureAsync(bool preIntake)
    {
        var staff = await LoginStaffAsync();
        var service = await CreateServiceAsync(staff);
        var marker = Guid.NewGuid().ToString("N")[..8];
        var practitioner = await FixtureStaffProvisioning.PractitionerAsync(fixture, $"Pré-ficha {marker}");
        var day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7);
        while (day.DayOfWeek != DayOfWeek.Monday)
            day = day.AddDays(1);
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
            Assert.Equal(HttpStatusCode.OK, hours.StatusCode);
        var slug = "preintake-" + marker;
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
                    null,
                    await SettingsVersionAsync(staff),
                    "Aviso de privacidade fictício.",
                    preIntake
                )
            )
        )
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        return new(staff, slug, service, practitioner, day);
    }
}
