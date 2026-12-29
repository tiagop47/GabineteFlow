using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Services;
using GabineteFlow.Scheduling.Availability;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class TodayExpiringAndPreIntakeTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public async Task Workspace_public_booking_slug_is_visible_for_reception_and_hidden_when_disabled()
    {
        await CreateBookablePractitionerAsync();
        var slug = "hoje-" + Guid.NewGuid().ToString("N")[..12];
        await SetOnlineBookingAsync(slug, true);

        using var reception = await Login("reception");
        var enabled = await reception.GetFromJsonAsync<JsonElement>("/api/workspace");
        Assert.Equal(slug, enabled.GetProperty("publicBookingSlug").GetString());

        var organizationId = await OrganizationIdAsync(fixture.ClinicId);
        var modules = new Mock<IOrganizationModules>();
        var licensed = true;
        modules
            .Setup(x =>
                x.HasModuleAsync(organizationId, OnlineBookingModule.Code, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(() => licensed);
        using var factory = fixture.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IOrganizationModules>();
                services.AddSingleton(modules.Object);
            })
        );
        using var admin = await Login(
            "admin",
            factory.CreateClient(
                new WebApplicationFactoryClientOptions
                {
                    BaseAddress = new Uri("https://localhost"),
                    AllowAutoRedirect = false,
                }
            )
        );
        var current = (await admin.GetFromJsonAsync<WorkspaceView>("/api/workspace"))!;
        Assert.Equal(slug, current.PublicBookingSlug);
        licensed = false;
        using var updated = await Send(
            admin,
            HttpMethod.Put,
            "/api/workspace",
            new UpdateWorkspace(current.Name, current.TimeZone, current.Name, current.TimeZone)
        );
        updated.EnsureSuccessStatusCode();
        Assert.Null((await updated.Content.ReadFromJsonAsync<WorkspaceView>())!.PublicBookingSlug);
        Assert.Null((await admin.GetFromJsonAsync<WorkspaceView>("/api/workspace"))!.PublicBookingSlug);

        await SetOnlineBookingAsync(slug, false);
        var disabled = await reception.GetFromJsonAsync<JsonElement>("/api/workspace");
        Assert.Equal(JsonValueKind.Null, disabled.GetProperty("publicBookingSlug").ValueKind);
    }

    [PostgresFact]
    public async Task Expiring_packs_are_role_gated_capped_ordered_and_clinic_isolated()
    {
        var now = DateTimeOffset.UtcNow;
        var org = await OrganizationIdAsync(fixture.ClinicId);
        var patient = await CreatePatientAsync(org, "Paciente Packs Hoje");

        var packs = new List<(Guid Id, DateTimeOffset ExpiresAt, int Remaining)>();
        for (var i = 0; i < 6; i++)
        {
            var expiresAt = now.AddDays(1 + i);
            var id = await CreatePackAsync(
                fixture.ClinicId,
                patient,
                $"Pack {i}",
                3 - Math.Min(i, 2),
                expiresAt
            );
            packs.Add((id, expiresAt, 3 - Math.Min(i, 2)));
        }

        await CreatePackAsync(fixture.ClinicId, patient, "Fora janela", 2, now.AddDays(9));
        await CreatePackAsync(fixture.ClinicId, patient, "Expirado", 2, now.AddMinutes(-5));

        var otherClinic = await CreateOtherClinicAsync(org);
        var otherPatient = await CreatePatientAsync(org, "Paciente Outra Clínica");
        await CreatePackAsync(otherClinic, otherPatient, "Outro gabinete", 1, now.AddDays(2));

        using var admin = await Login("admin");
        var adminJson = await admin.GetFromJsonAsync<JsonElement>("/api/today");
        var adminPacks = adminJson.GetProperty("expiringPacks");
        Assert.Equal(6, adminPacks.GetProperty("count").GetInt32());
        var items = adminPacks.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(5, items.Length);
        var ordered = packs.OrderBy(x => x.ExpiresAt).ThenBy(x => x.Id).Take(5).ToArray();
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(ordered[i].Id.ToString(), items[i].GetProperty("packId").GetString());
            Assert.Equal(patient.ToString(), items[i].GetProperty("patientId").GetString());
            Assert.Equal("Paciente Packs Hoje", items[i].GetProperty("patientName").GetString());
            Assert.False(items[i].GetProperty("emailFailed").GetBoolean());
        }

        using var reception = await Login("reception");
        var receptionJson = await reception.GetFromJsonAsync<JsonElement>("/api/today");
        Assert.Equal(6, receptionJson.GetProperty("expiringPacks").GetProperty("count").GetInt32());

        var practitionerUsername = await CreatePractitionerUserAsync(org);
        using var practitioner = await Login(practitionerUsername);
        var practitionerJson = await practitioner.GetFromJsonAsync<JsonElement>("/api/today");
        Assert.Equal(JsonValueKind.Null, practitionerJson.GetProperty("expiringPacks").ValueKind);
    }

    [PostgresFact]
    public async Task Purging_pre_intake_persists_the_erasure_and_releases_the_batch_from_tracking()
    {
        var now = new DateTimeOffset(2021, 1, 15, 9, 0, 0, TimeSpan.Zero);
        var clinic = fixture.ClinicId;
        var organization = await OrganizationIdAsync(clinic);
        var patient = await CreatePatientAsync(organization, "Paciente Retenção");
        var practitioner = await CreateBookablePractitionerAsync();
        var service = await CreateServiceAsync(clinic, "Consulta Retenção");
        const string owner = "portal-owner-retention";
        var appointment = await CreateOnlineAppointmentAsync(
            clinic,
            organization,
            patient,
            service,
            practitioner,
            now.AddDays(-40),
            owner,
            false,
            AppointmentStatus.Cancelled
        );
        await CreateSubmittedPreIntakeAsync(clinic, organization, appointment, patient, owner);
        await using var owned = fixture.Factory.Services.CreateAsyncScope();
        var db = owned.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var retainedScope = new Mock<IServiceScope>();
        retainedScope.SetupGet(x => x.ServiceProvider).Returns(owned.ServiceProvider);
        var scopeFactory = new Mock<IServiceScopeFactory>();
        scopeFactory.Setup(x => x.CreateScope()).Returns(retainedScope.Object);
        using var retention = new DataRetentionService(
            scopeFactory.Object,
            new ConfigurationBuilder().Build(),
            new FixedClock(now),
            NullLogger<DataRetentionService>.Instance
        );

        await retention.RunOnceAsync(default);

        Assert.Empty(db.ChangeTracker.Entries<AppointmentPreIntake>());
        var stored = await db
            .AppointmentPreIntakes.AsNoTracking()
            .SingleAsync(x => x.AppointmentId == appointment);
        Assert.Equal(PreIntakeStatus.Purged, stored.Status);
        Assert.Null(stored.MainReason);
    }

    [PostgresFact]
    public async Task Pre_intake_flags_are_exposed_without_clinical_text_for_reception()
    {
        var now = new DateTimeOffset(2026, 7, 15, 9, 0, 0, TimeSpan.Zero);
        var org = await OrganizationIdAsync(fixture.ClinicId);
        var patient = await CreatePatientAsync(org, "Paciente Pre Intake");
        var practitionerId = await CreateBookablePractitionerAsync();
        var service = await CreateServiceAsync(fixture.ClinicId, "Consulta Pre Intake");

        var submittedStart = now.AddHours(2);
        var pendingStart = now.AddHours(3);
        var submittedId = await CreateOnlineAppointmentAsync(
            fixture.ClinicId,
            org,
            patient,
            service,
            practitionerId,
            submittedStart,
            "portal-owner-1",
            false,
            AppointmentStatus.Scheduled
        );
        var pendingId = await CreateOnlineAppointmentAsync(
            fixture.ClinicId,
            org,
            patient,
            service,
            practitionerId,
            pendingStart,
            "portal-owner-2",
            false,
            AppointmentStatus.Scheduled
        );

        await SetOnlineBookingAsync("pre-" + Guid.NewGuid().ToString("N")[..10], true, true);
        await CreateSubmittedPreIntakeAsync(fixture.ClinicId, org, submittedId, patient, "portal-owner-1");

        using var factory = fixture.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
                services.AddSingleton<TimeProvider>(new FixedClock(now))
            )
        );
        using var reception = await Login(
            "reception",
            factory.CreateClient(
                new WebApplicationFactoryClientOptions
                {
                    BaseAddress = new Uri("https://localhost"),
                    AllowAutoRedirect = false,
                }
            )
        );
        using var response = await reception.GetAsync("/api/today");
        response.EnsureSuccessStatusCode();
        var raw = await response.Content.ReadAsStringAsync();
        var json = JsonSerializer.Deserialize<JsonElement>(raw);
        var appointments = json.GetProperty("agenda").GetProperty("appointments").EnumerateArray().ToArray();
        var submitted = appointments.Single(x => x.GetProperty("id").GetString() == submittedId.ToString());
        var pending = appointments.Single(x => x.GetProperty("id").GetString() == pendingId.ToString());

        Assert.True(submitted.GetProperty("hasPreIntake").GetBoolean());
        Assert.False(submitted.GetProperty("preIntakePending").GetBoolean());
        Assert.False(pending.GetProperty("hasPreIntake").GetBoolean());
        Assert.True(pending.GetProperty("preIntakePending").GetBoolean());

        foreach (var item in appointments)
        {
            var names = item.EnumerateObject().Select(p => p.Name).ToArray();
            Assert.DoesNotContain("mainReason", names);
            Assert.DoesNotContain("allergiesOrContraindications", names);
            Assert.DoesNotContain("currentMedicationOrConditions", names);
            Assert.DoesNotContain("additionalNotes", names);
            Assert.DoesNotContain("consentAcceptedAtUtc", names);
        }

        Assert.DoesNotContain("Motivo", raw);
        Assert.DoesNotContain("Alergias", raw);
        Assert.DoesNotContain("Medicação", raw);
        Assert.DoesNotContain("Notas", raw);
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

    private async Task<Guid> CreatePackAsync(
        Guid clinicId,
        Guid patientId,
        string name,
        int remainingSessions,
        DateTimeOffset? expiresAtUtc
    )
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var article = new Article(
            clinicId,
            $"{name} artigo {Guid.NewGuid():N}"[..40],
            10m,
            23m,
            ArticleKind.Product
        );
        var template = new SessionPackTemplate(
            clinicId,
            article.Id,
            null,
            Math.Max(remainingSessions, 1),
            null
        );
        var sale = Sale.Create(
            clinicId,
            [(article, 1)],
            PaymentMethod.Cash,
            patientId,
            "teste",
            DateTimeOffset.UtcNow,
            Guid.NewGuid().ToString("N")
        );
        var granted = Math.Max(remainingSessions, 1);
        var pack = new PatientSessionPack(
            clinicId,
            patientId,
            template.Id,
            sale.Id,
            sale.Lines[0].Id,
            name,
            null,
            granted,
            DateTimeOffset.UtcNow.AddDays(-10),
            expiresAtUtc
        );
        if (remainingSessions < granted)
        {
            pack.Adjust(remainingSessions - granted);
        }

        db.AddRange(article, template, sale, pack);
        await db.SaveChangesAsync();
        return pack.Id;
    }

    private async Task<Guid> CreateOtherClinicAsync(Guid organizationId)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var clinic = new Clinic(Guid.NewGuid(), "Outra clínica hoje " + Guid.NewGuid().ToString("N")[..8]);
        db.Clinics.Add(clinic);
        db.ClinicOrganizations.Add(new ClinicOrganization(clinic.Id, organizationId));
        await db.SaveChangesAsync();
        return clinic.Id;
    }

    private async Task<string> CreatePractitionerUserAsync(Guid organizationId)
    {
        var username = "pract-" + Guid.NewGuid().ToString("N")[..12];
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = new AppUser { UserName = username, ClinicId = fixture.ClinicId };
        var created = await users.CreateAsync(user, fixture.Password);
        Assert.True(created.Succeeded, string.Join(';', created.Errors.Select(e => e.Code)));
        var role = await users.AddToRoleAsync(user, "Practitioner");
        Assert.True(role.Succeeded, string.Join(';', role.Errors.Select(e => e.Code)));
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var staff = new StaffMember(organizationId, user.Id, "Profissional Hoje");
        var practitioner = new Practitioner(fixture.ClinicId, staff.Name);
        db.StaffMembers.Add(staff);
        db.Practitioners.Add(practitioner);
        db.PractitionerStaffLinks.Add(
            new PractitionerStaffLink(fixture.ClinicId, practitioner.Id, organizationId, staff.Id)
        );
        await db.SaveChangesAsync();
        return username;
    }

    private async Task<Guid> CreateBookablePractitionerAsync()
    {
        var name = "Profissional Hoje " + Guid.NewGuid().ToString("N")[..8];
        var practitionerId = await FixtureStaffProvisioning.PractitionerAsync(fixture, name);
        using var admin = await Login("admin");
        using var hours = await Send(
            admin,
            HttpMethod.Put,
            $"/api/practitioners/{practitionerId}/availability",
            new AvailabilityDefinition(
                true,
                [new WeeklyWindow((int)DayOfWeek.Wednesday, 9 * 60, 13 * 60)],
                [],
                0
            )
        );
        hours.EnsureSuccessStatusCode();
        return practitionerId;
    }

    private async Task<Guid> CreateServiceAsync(Guid clinicId, string name)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var service = new Service(clinicId, name, 30, 20m);
        db.Services.Add(service);
        await db.SaveChangesAsync();
        return service.Id;
    }

    private async Task<Guid> CreateOnlineAppointmentAsync(
        Guid clinicId,
        Guid organizationId,
        Guid patientId,
        Guid serviceId,
        Guid practitionerId,
        DateTimeOffset startsAt,
        string? portalOwnerId,
        bool pendingApproval,
        AppointmentStatus status
    )
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var patient = await db.Patients.SingleAsync(x => x.Id == patientId);
        var service = await db.Services.SingleAsync(x => x.Id == serviceId);
        var practitioner = await db.Practitioners.SingleAsync(x => x.Id == practitionerId);
        var appointment = Appointment.Schedule(
            clinicId,
            patient,
            service,
            practitioner,
            startsAt,
            30,
            20m,
            null
        );
        appointment.MarkOnlineRequest(startsAt.AddMinutes(-30), portalOwnerId);
        if (!pendingApproval)
        {
            appointment.ApproveOnlineRequest();
        }

        if (
            status is AppointmentStatus.Confirmed or AppointmentStatus.Cancelled
            && !appointment.PendingApproval
        )
        {
            appointment.Transition(status, startsAt.AddMinutes(-5));
        }

        db.Appointments.Add(appointment);
        await db.SaveChangesAsync();
        return appointment.Id;
    }

    private async Task CreateSubmittedPreIntakeAsync(
        Guid clinicId,
        Guid organizationId,
        Guid appointmentId,
        Guid patientId,
        string portalOwnerId
    )
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var intake = new AppointmentPreIntake(
            clinicId,
            organizationId,
            appointmentId,
            patientId,
            portalOwnerId
        );
        intake.Submit("Motivo", "Alergias", "Medicação", "Notas", DateTimeOffset.UtcNow);
        db.AppointmentPreIntakes.Add(intake);
        await db.SaveChangesAsync();
    }

    private async Task SetOnlineBookingAsync(string slug, bool enabled, bool preIntakeEnabled = false)
    {
        using var admin = await Login("admin");
        using var currentResponse = await admin.GetAsync("/api/online-booking/settings");
        currentResponse.EnsureSuccessStatusCode();
        var version =
            currentResponse.StatusCode == HttpStatusCode.NoContent
                ? 0
                : (await currentResponse.Content.ReadFromJsonAsync<JsonElement>())
                    .GetProperty("version")
                    .GetInt32();
        var services = await admin.GetFromJsonAsync<JsonElement>("/api/services?pageSize=100");
        var serviceIds = services
            .EnumerateArray()
            .Select(x => x.GetProperty("id").GetGuid())
            .Take(1)
            .ToArray();
        if (serviceIds.Length == 0)
        {
            serviceIds = [await CreateServiceAsync(fixture.ClinicId, "Serviço Booking")];
        }

        var body = new
        {
            enabled,
            slug,
            minNoticeHours = 0,
            maxDaysAhead = 30,
            serviceIds,
            intro = (string?)null,
            version,
            privacyNotice = preIntakeEnabled ? "Aviso de privacidade" : (string?)null,
            preIntakeEnabled,
        };
        using var response = await Send(admin, HttpMethod.Put, "/api/online-booking/settings", body);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private async Task<HttpClient> Login(string username, HttpClient? client = null)
    {
        client ??= fixture.Client();
        using var response = await Send(
            client,
            HttpMethod.Post,
            "/api/auth/login",
            new { username, password = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return client;
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()
        {
            return now;
        }
    }

    private static async Task<HttpResponseMessage> Send(
        HttpClient client,
        HttpMethod method,
        string path,
        object value
    )
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(value) };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        return await client.SendAsync(request);
    }
}
