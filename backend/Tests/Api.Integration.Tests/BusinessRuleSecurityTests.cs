using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Api.Team;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using GabineteFlow.Scheduling.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Npgsql;

namespace GabineteFlow.Api.Integration.Tests;

// A practitioner reads and writes clinical records only of patients they treat; others' confidential notes stay hidden.
public sealed partial class BusinessRuleSecurityTests : IAsyncLifetime
{
    private readonly PostgresFixture fixture = new();

    private static readonly JsonSerializerOptions WebJsonOptions = new(JsonSerializerDefaults.Web);

    public Task InitializeAsync()
    {
        return fixture.InitializeAsync();
    }

    public Task DisposeAsync()
    {
        return fixture.DisposeAsync();
    }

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

        public ValueTask DisposeAsync()
        {
            return Factory.DisposeAsync();
        }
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
            new SubscriptionModule(Guid.NewGuid(), sub.Id, "Reports", ModuleScope.Organization, null, now),
            new OrganizationLeader(org.Id, adminId)
        );
        await admin.SaveChangesAsync();
        return new World(new TenantFactory(fixture.Connection), org.Id, clinic, secondClinic, foreignClinic);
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

    private static ScheduleAppointment Booking(
        (Guid Patient, Guid Service) resources,
        Guid practitioner,
        string start = "2030-01-07T09:00:00Z"
    )
    {
        return new ScheduleAppointment(resources.Patient, resources.Service, practitioner, start);
    }

    [PostgresFact]
    public async Task Audit_self_booking_must_not_grant_clinical_access()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var first = await Employee(world, leader);
        var second = await Employee(world, leader);
        var resources = await Resources(world.Clinic);
        await Record(leader, resources.Patient, second.Practitioner, "Sensitive historical note", false);
        using var employee = await Login(world, first.Username);
        using var before = await employee.GetAsync($"/api/patients/{resources.Patient}/clinical-records");
        Assert.Equal(HttpStatusCode.Forbidden, before.StatusCode);
        var forgedRequest = JsonSerializer
            .SerializeToNode(Booking(resources, first.Practitioner), WebJsonOptions)!
            .AsObject();
        forgedRequest["clinicalAccessAuthorized"] = true;
        using var forged = await Send(
            employee,
            HttpMethod.Post,
            "/api/appointments",
            forgedRequest,
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        using var booking = await Send(
            employee,
            HttpMethod.Post,
            "/api/appointments",
            Booking(resources, first.Practitioner),
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.Created, booking.StatusCode);
        using var after = await employee.GetAsync($"/api/patients/{resources.Patient}/clinical-records");
        Assert.Equal(HttpStatusCode.Forbidden, after.StatusCode);
        var booked = (await booking.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var forgedGrant = await Send(
            employee,
            HttpMethod.Post,
            $"/api/appointments/{booked}/authorize-clinical-access",
            version: 1
        );
        Assert.Equal(HttpStatusCode.Forbidden, forgedGrant.StatusCode);
        using var ownConfirmation = await Send(
            employee,
            HttpMethod.Post,
            $"/api/appointments/{booked}/confirm",
            version: 1
        );
        Assert.Equal(HttpStatusCode.OK, ownConfirmation.StatusCode);
        using var stillDenied = await employee.GetAsync(
            $"/api/patients/{resources.Patient}/clinical-records"
        );
        Assert.Equal(HttpStatusCode.Forbidden, stillDenied.StatusCode);
        using var grant = await Send(
            leader,
            HttpMethod.Post,
            $"/api/appointments/{booked}/authorize-clinical-access",
            version: 2
        );
        Assert.Equal(HttpStatusCode.OK, grant.StatusCode);
        var records = await employee.GetFromJsonAsync<JsonElement[]>(
            $"/api/patients/{resources.Patient}/clinical-records"
        );
        Assert.Contains(records!, x => x.GetProperty("title").GetString() == "Sensitive historical note");
        using var staleGrant = await Send(
            leader,
            HttpMethod.Post,
            $"/api/appointments/{booked}/authorize-clinical-access",
            version: 2
        );
        Assert.Equal(HttpStatusCode.PreconditionFailed, staleGrant.StatusCode);
        using var cancelled = await Send(
            employee,
            HttpMethod.Post,
            $"/api/appointments/{booked}/cancel",
            version: 3
        );
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        using var revoked = await employee.GetAsync($"/api/patients/{resources.Patient}/clinical-records");
        Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);
    }

    [PostgresFact]
    public async Task Invalid_payment_enums_are_rejected_over_http_and_by_database_constraints()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        foreach (
            var body in new object[]
            {
                new
                {
                    type = "Income",
                    method = 999,
                    amount = 100,
                    description = "Invalid method",
                },
                new
                {
                    type = 999,
                    method = "Cash",
                    amount = 100,
                    description = "Invalid type",
                },
                new
                {
                    type = -1,
                    method = "Cash",
                    amount = 100,
                    description = "Negative type",
                },
                new
                {
                    type = "Income",
                    amount = 100,
                    description = "Missing method",
                },
                new
                {
                    method = "Cash",
                    amount = 100,
                    description = "Missing type",
                },
            }
        )
        {
            using var response = await Send(leader, HttpMethod.Post, "/api/cash-register/movements", body);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        using var valid = await Send(
            leader,
            HttpMethod.Post,
            "/api/cash-register/movements",
            new
            {
                type = "Income",
                method = "Cash",
                amount = 100,
                description = "Valid movement",
            }
        );
        Assert.Equal(HttpStatusCode.Created, valid.StatusCode);
        var id = (await valid.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var invalidMethod = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE \"CashMovements\" SET \"Method\" = '999' WHERE \"Id\" = {id}"
            )
        );
        Assert.Equal("23514", invalidMethod.SqlState);
        var invalidType = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE \"CashMovements\" SET \"Type\" = '999' WHERE \"Id\" = {id}"
            )
        );
        Assert.Equal("23514", invalidType.SqlState);
    }

    [PostgresFact]
    public async Task Upgrade_requires_review_of_existing_clinical_access_and_preserves_receipts()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var employee = await Employee(world, leader);
        var resources = await Resources(world.Clinic);
        using var booked = await Send(
            leader,
            HttpMethod.Post,
            "/api/appointments",
            Booking(resources, employee.Practitioner),
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.Created, booked.StatusCode);
        var appointment = await booked.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(appointment.GetProperty("clinicalAccessAuthorized").GetBoolean());
        var id = appointment.GetProperty("id").GetGuid();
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
                amount = 35m,
                description = "Existing receipt",
            }
        );
        Assert.Equal(HttpStatusCode.Created, paid.StatusCode);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var migrator =
            Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>(
                db
            );
        await migrator.MigrateAsync("20261019222252_ReviewSecurityAndBooking");
        try
        {
            await migrator.MigrateAsync();
            var restored = await db.Appointments.AsNoTracking().SingleAsync(x => x.Id == id);
            Assert.False(restored.ClinicalAccessAuthorized);
            Assert.True(restored.PaymentRecorded);
            var receipt = await db.CashMovements.AsNoTracking().SingleAsync(x => x.AppointmentId == id);
            Assert.Equal(35m, receipt.Amount);
            using var authorized = await Send(
                leader,
                HttpMethod.Post,
                $"/api/appointments/{id}/authorize-clinical-access",
                // The cash receipt claimed the appointment and bumped its version.
                version: 2
            );
            Assert.Equal(HttpStatusCode.OK, authorized.StatusCode);
        }
        finally
        {
            await migrator.MigrateAsync();
        }
    }

    [PostgresFact]
    public async Task Partial_payment_never_claims_the_receipt_and_full_payment_remains_possible()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var first = await Employee(world, leader);
        var resources = await Resources(world.Clinic);
        using var booking = await Send(
            leader,
            HttpMethod.Post,
            "/api/appointments",
            Booking(resources, first.Practitioner),
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.Created, booking.StatusCode);
        var appointment = (await booking.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("id")
            .GetGuid();
        using var payment = await Send(
            leader,
            HttpMethod.Post,
            "/api/cash-register/movements",
            new
            {
                appointmentId = appointment,
                patientId = resources.Patient,
                type = "Income",
                method = "Cash",
                amount = 0.01m,
                description = "One cent for a 35 EUR appointment",
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, payment.StatusCode);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.False(
            await db.Appointments.Where(x => x.Id == appointment).Select(x => x.PaymentRecorded).SingleAsync()
        );
        Assert.False(await db.CashMovements.AnyAsync(x => x.AppointmentId == appointment));
        using var full = await Send(
            leader,
            HttpMethod.Post,
            "/api/cash-register/movements",
            new
            {
                appointmentId = appointment,
                patientId = resources.Patient,
                type = "Income",
                method = "Cash",
                amount = 35m,
                description = "Full payment",
            }
        );
        Assert.Equal(HttpStatusCode.Created, full.StatusCode);
        using var repeated = await Send(
            leader,
            HttpMethod.Post,
            "/api/cash-register/movements",
            new
            {
                appointmentId = appointment,
                patientId = resources.Patient,
                type = "Income",
                method = "Cash",
                amount = 35m,
                description = "Repeated payment",
            }
        );
        Assert.Equal(HttpStatusCode.Conflict, repeated.StatusCode);
    }

    [PostgresFact]
    public async Task Audit_agenda_must_not_silently_omit_the_1001st_appointment()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var first = await Employee(world, leader);
        var resources = await Resources(world.Clinic);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var patient = await db.Patients.SingleAsync(x => x.Id == resources.Patient);
        var service = await db.Services.SingleAsync(x => x.Id == resources.Service);
        var practitioner = await db.Practitioners.SingleAsync(x => x.Id == first.Practitioner);
        var start = DateTimeOffset.Parse("2030-01-07T09:00:00Z");
        db.ChangeTracker.AutoDetectChangesEnabled = false;
        await db.ClinicOrganizations.Where(x => x.ClinicId == world.Clinic).LoadAsync();
        db.Appointments.AddRange(
            Enumerable
                .Range(0, 1001)
                .Select(i =>
                    Appointment.Schedule(
                        world.Clinic,
                        patient,
                        service,
                        practitioner,
                        start.AddMinutes(i * 5),
                        5,
                        null,
                        null
                    )
                )
        );
        await db.SaveChangesAsync();
        var items = await leader.GetFromJsonAsync<JsonElement[]>(
            "/api/appointments?from=2030-01-07T00:00:00Z&to=2030-01-15T00:00:00Z"
        );
        Assert.Equal(1001, items!.Length);
        var report = await leader.GetFromJsonAsync<ActivityReport>(
            "/api/reports/activity?from=2030-01-07T00:00:00Z&to=2030-01-29T00:00:00Z"
        );
        Assert.Equal(1001, report!.TotalAppointments);
        Assert.Equal(35035m, report.TotalExpectedRevenue);
        db.Appointments.AddRange(
            Enumerable
                .Range(1001, 4000)
                .Select(i =>
                    Appointment.Schedule(
                        world.Clinic,
                        patient,
                        service,
                        practitioner,
                        start.AddMinutes(i * 5),
                        5,
                        null,
                        null
                    )
                )
        );
        await db.SaveChangesAsync();
        using var oversized = await leader.GetAsync(
            "/api/appointments?from=2030-01-07T00:00:00Z&to=2030-01-29T00:00:00Z"
        );
        Assert.Equal(HttpStatusCode.BadRequest, oversized.StatusCode);
        report = await leader.GetFromJsonAsync<ActivityReport>(
            "/api/reports/activity?from=2030-01-07T00:00:00Z&to=2030-01-29T00:00:00Z"
        );
        Assert.Equal(5001, report!.TotalAppointments);
        Assert.Equal(175035m, report.TotalExpectedRevenue);
        Assert.Equal(5001, Assert.Single(report.ByPractitioner).TotalAppointments);
        Assert.Equal(5001, Assert.Single(report.ByService).TotalAppointments);
    }

    [Theory]
    [InlineData(0, 0, 0, "Quebra")]
    [InlineData(0, 100, 0, "Exato")]
    [InlineData(0, 101, 0, "Sobra")]
    [InlineData(100, 0, 0, "Divergente")]
    [InlineData(0, 0, 100, "Divergente")]
    public async Task Close_checks_each_payment_method_even_when_differences_cancel_out(
        int cash,
        int card,
        int mbWay,
        string expectedStatus
    )
    {
        var repo = new Mock<IClinicRepository>();
        var xd = new Mock<IXdIntegrationService>();
        var clinicId = Guid.NewGuid();
        repo.Setup(x => x.GetWorkspaceAsync(clinicId, default))
            .ReturnsAsync(new WorkspaceView(clinicId, "Audit", "Europe/Lisbon"));
        IReadOnlyList<CashMovementView> movements = new[]
        {
            new CashMovementView(
                Guid.NewGuid(),
                null,
                null,
                null,
                Domain.Enums.CashMovementType.Income,
                Domain.Enums.PaymentMethod.Card,
                100m,
                "Card payment",
                DateTimeOffset.UtcNow,
                "actor"
            ),
        };
        repo.Setup(x =>
                x.CloseCashDayAsync(
                    It.IsAny<ClinicContext>(),
                    It.IsAny<BlindCashCloseRequest>(),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<string>(),
                    default
                )
            )
            .ReturnsAsync(
                (
                    ClinicContext ctx,
                    BlindCashCloseRequest req,
                    DateTimeOffset closedAt,
                    string _,
                    CancellationToken _
                ) =>
                {
                    var date = Application.Services.CashRegisterCalculator.ParseOrToday(
                        req.Date,
                        closedAt,
                        TimeZoneInfo.Utc
                    );
                    var summary = Application.Services.CashRegisterCalculator.Summarize(date, movements);
                    var closure = Application.Services.CashRegisterCalculator.BuildClosure(
                        ctx.ClinicId,
                        date,
                        ctx.ActorId,
                        closedAt,
                        req,
                        summary
                    );
                    return (closure, summary);
                }
            );
        xd.SetupGet(x => x.Capabilities).Returns(new XdCapabilities(false, false));
        var xdRepository = Mock.Of<IXdCustomerLinkRepository>();
        var application = new Application.Services.ClinicApplication(
            repo.Object,
            repo.Object,
            repo.Object,
            repo.Object,
            xdRepository,
            xd.Object,
            TimeProvider.System,
            modules: null,
            new AppointmentApplication(repo.Object, TimeProvider.System),
            new CashRegisterApplicationService(
                repo.Object,
                repo.Object,
                repo.Object,
                xd.Object,
                TimeProvider.System
            ),
            new ClinicalRecordsApplicationService(repo.Object, repo.Object, repo.Object, TimeProvider.System),
            new XdCustomerSyncApplicationService(repo.Object, xdRepository, xd.Object, TimeProvider.System),
            new ClinicCatalogApplicationService(repo.Object)
        );
        var result = await application.PerformBlindCashCloseAsync(
            new ClinicContext(clinicId, "actor"),
            new BlindCashCloseRequest("2026-10-20", cash, card, mbWay, null),
            default
        );
        Assert.Equal((decimal)cash + card + mbWay - 100m, result.TotalDifference);
        Assert.Equal(expectedStatus, result.Status);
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
