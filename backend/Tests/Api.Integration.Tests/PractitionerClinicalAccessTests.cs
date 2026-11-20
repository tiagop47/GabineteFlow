using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Api.Team;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace GabineteFlow.Api.Integration.Tests;

// A practitioner reads and writes clinical records only of patients they treat; others' confidential notes stay hidden.
public sealed class PractitionerClinicalAccessTests : IAsyncLifetime
{
    private readonly PostgresFixture fixture = new();

    public Task InitializeAsync() => fixture.InitializeAsync();

    public Task DisposeAsync() => fixture.DisposeAsync();

    private sealed class TenantFactory(string connection) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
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

        public ValueTask DisposeAsync() => Factory.DisposeAsync();
    }

    private async Task<World> CreateWorld()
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
        return new(new TenantFactory(fixture.Connection), org.Id, clinic, secondClinic, foreignClinic);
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
            request.Headers.Add("Idempotency-Key", key);
        if (version.HasValue)
            request.Headers.Add("If-Match", $"\"{version}\"");
        return await client.SendAsync(request);
    }

    private async Task<HttpClient> Login(World world, string username = "admin", Guid? clinic = null)
    {
        var client = world.Factory.CreateClient(
            new() { BaseAddress = new("https://localhost"), AllowAutoRedirect = false }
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
    ) =>
        new
        {
            patientId = resources.Patient,
            serviceId = resources.Service,
            practitionerId = practitioner,
            startsAt = start,
        };

    [PostgresFact]
    public async Task Practitioners_see_and_write_only_their_patients_records_and_never_others_confidential_notes()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var first = await Employee(world, leader);
        var second = await Employee(world, leader);
        var treated = await Resources(world.Clinic);
        var stranger = await Resources(world.Clinic);
        foreach (
            var (resources, practitioner, start) in new[]
            {
                (treated, first.Practitioner, "2030-02-04T09:00:00Z"),
                (stranger, second.Practitioner, "2030-02-04T10:00:00Z"),
            }
        )
        {
            using var booked = await Send(
                leader,
                HttpMethod.Post,
                "/api/appointments",
                Booking(resources, practitioner, start),
                Guid.NewGuid().ToString()
            );
            Assert.True(
                booked.StatusCode == HttpStatusCode.Created,
                await booked.Content.ReadAsStringAsync()
            );
        }
        var othersShared = await Record(
            leader,
            treated.Patient,
            second.Practitioner,
            "Partilhado",
            confidential: false
        );
        await Record(
            leader,
            treated.Patient,
            second.Practitioner,
            "Confidencial do colega",
            confidential: true
        );

        using var employee = await Login(world, first.Username);
        var timeline = await employee.GetFromJsonAsync<JsonElement[]>(
            $"/api/patients/{treated.Patient}/clinical-records"
        );
        Assert.Contains(timeline!, r => r.GetProperty("title").GetString() == "Partilhado");
        Assert.DoesNotContain(timeline!, r => r.GetProperty("title").GetString() == "Confidencial do colega");

        var own = await Record(
            employee,
            treated.Patient,
            first.Practitioner,
            "Registo próprio",
            confidential: true
        );
        using var asColleague = await Send(
            employee,
            HttpMethod.Post,
            $"/api/patients/{treated.Patient}/clinical-records",
            new
            {
                practitionerId = second.Practitioner,
                type = "Evolution",
                title = "Em nome de outro",
                notes = "x",
            }
        );
        Assert.Equal(HttpStatusCode.Forbidden, asColleague.StatusCode);
        using var editOthers = await Send(
            employee,
            HttpMethod.Put,
            $"/api/patients/{treated.Patient}/clinical-records/{othersShared}",
            new
            {
                type = "Evolution",
                title = "Alterado",
                notes = "x",
            }
        );
        Assert.Equal(HttpStatusCode.Forbidden, editOthers.StatusCode);
        using var editOwn = await Send(
            employee,
            HttpMethod.Put,
            $"/api/patients/{treated.Patient}/clinical-records/{own}",
            new
            {
                type = "Evolution",
                title = "Registo próprio revisto",
                version = 1,
                notes = "y",
                isConfidential = true,
            }
        );
        Assert.True(editOwn.StatusCode == HttpStatusCode.OK, await editOwn.Content.ReadAsStringAsync());
        var updated = await editOwn.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, updated.GetProperty("version").GetInt32());
        using var stale = await Send(
            employee,
            HttpMethod.Put,
            $"/api/patients/{treated.Patient}/clinical-records/{own}",
            new
            {
                type = "Evolution",
                title = "Formulário antigo",
                notes = "Não pode substituir",
                version = 1,
            }
        );
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        var after = await employee.GetFromJsonAsync<JsonElement[]>(
            $"/api/patients/{treated.Patient}/clinical-records"
        );
        Assert.Equal(
            "y",
            after!.Single(r => r.GetProperty("id").GetGuid() == own).GetProperty("notes").GetString()
        );

        using var notTreated = await employee.GetAsync($"/api/patients/{stranger.Patient}/clinical-records");
        Assert.Equal(HttpStatusCode.Forbidden, notTreated.StatusCode);
        using var writeNotTreated = await Send(
            employee,
            HttpMethod.Post,
            $"/api/patients/{stranger.Patient}/clinical-records",
            new
            {
                practitionerId = first.Practitioner,
                type = "Evolution",
                title = "x",
                notes = "x",
            }
        );
        Assert.Equal(HttpStatusCode.Forbidden, writeNotTreated.StatusCode);

        // Authorship alone grants nothing: the colleague has no appointment with this patient. The admin sees everything.
        using var colleague = await Login(world, second.Username);
        using var colleagueRead = await colleague.GetAsync(
            $"/api/patients/{treated.Patient}/clinical-records"
        );
        Assert.Equal(HttpStatusCode.Forbidden, colleagueRead.StatusCode);
        var all = await leader.GetFromJsonAsync<JsonElement[]>(
            $"/api/patients/{treated.Patient}/clinical-records"
        );
        Assert.Equal(3, all!.Length);
    }

    [PostgresFact]
    public async Task Clinical_creation_replays_one_record_and_rechecks_patient_access()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var member = await Employee(world, leader);
        var treated = await Resources(world.Clinic);
        using var booked = await Send(
            leader,
            HttpMethod.Post,
            "/api/appointments",
            Booking(treated, member.Practitioner),
            "clinical-booking"
        );
        Assert.Equal(HttpStatusCode.Created, booked.StatusCode);
        var appointment = await booked.Content.ReadFromJsonAsync<JsonElement>();

        using var employee = await Login(world, member.Username);
        var endpoint = $"/api/patients/{treated.Patient}/clinical-records";
        var body = new
        {
            practitionerId = member.Practitioner,
            type = "Evolution",
            title = "Evolução de teste",
            notes = "Notas sintéticas",
            isConfidential = true,
        };
        const string key = "clinical-replay";

        using var first = await Send(employee, HttpMethod.Post, endpoint, body, key);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var created = await first.Content.ReadFromJsonAsync<JsonElement>();

        using var replay = await Send(employee, HttpMethod.Post, endpoint, body, key);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Equal(first.Headers.Location, replay.Headers.Location);
        Assert.True(JsonElement.DeepEquals(created, await replay.Content.ReadFromJsonAsync<JsonElement>()));

        using var conflict = await Send(
            employee,
            HttpMethod.Post,
            endpoint,
            body with
            {
                notes = "Outras notas",
            },
            key
        );
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);

        var otherPatient = await Resources(world.Clinic);
        using var otherBooked = await Send(
            leader,
            HttpMethod.Post,
            "/api/appointments",
            Booking(otherPatient, member.Practitioner, "2030-01-07T10:00:00Z"),
            "clinical-booking-other-patient"
        );
        Assert.Equal(HttpStatusCode.Created, otherBooked.StatusCode);
        using var otherPatientConflict = await Send(
            employee,
            HttpMethod.Post,
            $"/api/patients/{otherPatient.Patient}/clinical-records",
            body,
            key
        );
        Assert.Equal(HttpStatusCode.Conflict, otherPatientConflict.StatusCode);

        using var emptyKey = await Send(employee, HttpMethod.Post, endpoint, body, "   ");
        Assert.Equal(HttpStatusCode.BadRequest, emptyKey.StatusCode);

        using var duplicateHeaderRequest = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(body),
        };
        duplicateHeaderRequest.Headers.TryAddWithoutValidation("Idempotency-Key", new[] { "dup-1", "dup-2" });
        using var duplicateHeader = await employee.SendAsync(duplicateHeaderRequest);
        Assert.Equal(HttpStatusCode.BadRequest, duplicateHeader.StatusCode);

        using var differentActor = await Send(leader, HttpMethod.Post, endpoint, body, key);
        Assert.Equal(HttpStatusCode.Created, differentActor.StatusCode);
        var leaderCreated = await differentActor.Content.ReadFromJsonAsync<JsonElement>();
        Assert.NotEqual(created.GetProperty("id").GetGuid(), leaderCreated.GetProperty("id").GetGuid());

        var appointmentId = appointment.GetProperty("id").GetGuid();
        using var cancelled = await Send(
            leader,
            HttpMethod.Post,
            $"/api/appointments/{appointmentId}/cancel",
            version: appointment.GetProperty("version").GetInt32()
        );
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);

        using var denied = await Send(employee, HttpMethod.Post, endpoint, body, key);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.DoesNotContain(body.notes, await denied.Content.ReadAsStringAsync());

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var submissions = await db
            .ClinicalRecordSubmissions.Where(x => x.ClinicId == world.Clinic)
            .ToListAsync();
        Assert.Equal(2, submissions.Count);
        Assert.All(
            submissions,
            s =>
            {
                Assert.NotEqual(default, s.CreatedAt);
                Assert.DoesNotContain(key, s.KeyHash, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(body.title, s.RequestHash, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(body.notes, s.RequestHash, StringComparison.OrdinalIgnoreCase);
            }
        );
        Assert.Equal(
            2,
            await db.ClinicalRecords.CountAsync(x =>
                x.ClinicId == world.Clinic && x.PatientId == treated.Patient
            )
        );
    }

    [PostgresFact]
    public async Task Concurrent_clinical_duplicates_create_one_record_and_one_audit()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var member = await Employee(world, leader);
        var patient = (await Resources(world.Clinic)).Patient;
        var endpoint = $"/api/patients/{patient}/clinical-records";
        var body = new
        {
            practitionerId = member.Practitioner,
            type = "Evolution",
            title = "Evolução de teste",
            notes = "Notas sintéticas",
        };

        var requests = Enumerable
            .Range(0, 4)
            .Select(async _ =>
            {
                using var response = await Send(
                    leader,
                    HttpMethod.Post,
                    endpoint,
                    body,
                    "clinical-concurrent"
                );
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                var record = await response.Content.ReadFromJsonAsync<JsonElement>();
                return record.GetProperty("id").GetGuid();
            });
        var recordId = Assert.Single((await Task.WhenAll(requests)).Distinct());
        await AssertSingleClinicalCreation(world.Clinic, patient, recordId);
    }

    private async Task AssertSingleClinicalCreation(Guid clinicId, Guid patientId, Guid recordId)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var records = await db
            .ClinicalRecords.Where(x => x.ClinicId == clinicId && x.PatientId == patientId)
            .Select(x => x.Id)
            .ToListAsync();
        Assert.Equal(recordId, Assert.Single(records));
        Assert.Equal(
            1,
            await db.AuditEntries.CountAsync(x =>
                x.ClinicId == clinicId && x.ResourceId == recordId && x.Action == "ClinicalRecord.Created"
            )
        );
    }

    private static async Task<Guid> Record(
        HttpClient client,
        Guid patient,
        Guid practitioner,
        string title,
        bool confidential
    )
    {
        using var response = await Send(
            client,
            HttpMethod.Post,
            $"/api/patients/{patient}/clinical-records",
            new
            {
                practitionerId = practitioner,
                type = "Consultation",
                title,
                notes = "Notas",
                isConfidential = confidential,
            }
        );
        Assert.True(
            response.StatusCode == HttpStatusCode.Created,
            await response.Content.ReadAsStringAsync()
        );
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }
}
