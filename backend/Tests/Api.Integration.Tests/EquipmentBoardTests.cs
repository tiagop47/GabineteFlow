using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using GabineteFlow.Scheduling.Availability;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace GabineteFlow.Api.Integration.Tests;

// Reception board and public "next free" per machine. The server clock is fixed so statuses
// (session, cleanup, maintenance) are deterministic; all data is synthetic.
public sealed class EquipmentBoardTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public async Task Board_reports_session_cleaning_maintenance_and_next_free_from_the_server_clock()
    {
        const string day = "2032-04-05";
        var admin = await Login(fixture.Client(), "admin");
        var cleaningMachine = await Machine(admin, "Solário A " + Suffix(), 5);
        var cleaningService = await MachineService(admin, "Solário A 20 " + Suffix(), cleaningMachine);
        var parallelMachine = await Machine(admin, "Solário B " + Suffix(), 0);
        var parallelService = await MachineService(admin, "Solário B 20 " + Suffix(), parallelMachine);
        var brokenMachine = await Machine(admin, "Solário C " + Suffix(), 0, maintenance: true);
        var practitioner = await FixtureStaffProvisioning.PractitionerAsync(fixture, "Profissional quadro");
        var first = await Patient(admin, "Ana Fictícia Quadro");
        var second = await Patient(admin, "Bruno Fictício Quadro");
        // Same practitioner, two machine-only sessions in parallel on different machines.
        await Book(admin, practitioner, first, cleaningService, $"{day}T10:00:00+00:00");
        await Book(admin, practitioner, second, parallelService, $"{day}T10:10:00+00:00");

        var reception = await Login(ClockClient(At(day, "10:22")), "reception");
        var response = await reception.GetAsync($"/api/equipment/board?date={day}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var board = (await response.Content.ReadFromJsonAsync<JsonElement>())!;
        Assert.Equal(At(day, "10:22"), board.GetProperty("nowUtc").GetDateTimeOffset());

        var cleaning = Item(board, cleaningMachine);
        Assert.Equal("Cleaning", cleaning.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, cleaning.GetProperty("currentEndsAtUtc").ValueKind);
        Assert.Equal(At(day, "10:25"), cleaning.GetProperty("busyUntilUtc").GetDateTimeOffset());
        Assert.Equal(At(day, "10:25"), cleaning.GetProperty("nextFreeStartsAtUtc").GetDateTimeOffset());
        Assert.Equal(cleaningService, cleaning.GetProperty("nextFreeServiceId").GetGuid());
        var session = Assert.Single(cleaning.GetProperty("sessions").EnumerateArray());
        Assert.Equal("Ana Fictícia Quadro", session.GetProperty("patientName").GetString());
        Assert.Equal(20, session.GetProperty("durationMinutes").GetInt32());
        Assert.Equal(At(day, "10:25"), session.GetProperty("busyUntilUtc").GetDateTimeOffset());

        var running = Item(board, parallelMachine);
        Assert.Equal("InSession", running.GetProperty("status").GetString());
        Assert.Equal(At(day, "10:30"), running.GetProperty("currentEndsAtUtc").GetDateTimeOffset());
        Assert.Equal(At(day, "10:30"), running.GetProperty("nextFreeStartsAtUtc").GetDateTimeOffset());

        var broken = Item(board, brokenMachine);
        Assert.Equal("Maintenance", broken.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, broken.GetProperty("nextFreeStartsAtUtc").ValueKind);

        // After the cleanup ends the machine is free again.
        var later = await Login(ClockClient(At(day, "10:26")), "reception");
        var afterCleanup = await later.GetFromJsonAsync<JsonElement>(
            $"/api/equipment/board?equipmentId={cleaningMachine}"
        );
        var free = Assert.Single(afterCleanup.GetProperty("items").EnumerateArray());
        Assert.Equal("Free", free.GetProperty("status").GetString());
        Assert.Equal(At(day, "10:30"), free.GetProperty("nextFreeStartsAtUtc").GetDateTimeOffset());
    }

    [PostgresFact]
    public async Task Board_rejects_machines_of_another_clinic_and_invalid_dates()
    {
        var foreign = await SeedForeignEquipment();
        var reception = await Login(fixture.Client(), "reception");
        var response = await reception.GetAsync($"/api/equipment/board?equipmentId={foreign}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var unknown = await reception.GetAsync($"/api/equipment/board?equipmentId={Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        var invalid = await reception.GetAsync("/api/equipment/board?date=05-04-2032");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var board = await reception.GetFromJsonAsync<JsonElement>("/api/equipment/board");
        Assert.DoesNotContain(
            board.GetProperty("items").EnumerateArray(),
            x => x.GetProperty("id").GetGuid() == foreign
        );
        var anonymous = await fixture.Client().GetAsync("/api/equipment/board");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    [PostgresFact]
    public async Task Board_needs_team_agenda_permission_and_never_shows_other_clinics_machines()
    {
        var admin = await Login(fixture.Client(), "admin");
        var own = await Machine(admin, "Solário acesso " + Suffix(), 0);
        var foreign = await SeedForeignEquipment();

        var denied = await FixtureStaffProvisioning.PractitionerAccountAsync(
            fixture,
            "Profissional sem agenda"
        );
        var employee = await Login(fixture.Client(), denied.Username);
        var forbidden = await employee.GetAsync("/api/equipment/board");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        var filtered = await employee.GetAsync($"/api/equipment/board?equipmentId={foreign}");
        Assert.Equal(HttpStatusCode.Forbidden, filtered.StatusCode);

        var allowed = await FixtureStaffProvisioning.PractitionerAccountAsync(
            fixture,
            "Profissional com agenda"
        );
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var staff = await db.StaffMembers.SingleAsync(x => x.Id == allowed.StaffMemberId);
            staff.SetPermissions([StaffPermissions.TeamAgenda]);
            await db.SaveChangesAsync();
        }

        var board = await Login(fixture.Client(), allowed.Username);
        var response = await board.GetAsync("/api/equipment/board");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var items = (await response.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("items")
            .EnumerateArray();
        Assert.Contains(items, x => x.GetProperty("id").GetGuid() == own);
        Assert.DoesNotContain(items, x => x.GetProperty("id").GetGuid() == foreign);
        var other = await board.GetAsync($"/api/equipment/board?equipmentId={foreign}");
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
    }

    [PostgresFact]
    public async Task Public_availability_shows_only_published_machines_without_personal_data()
    {
        const string day = "2032-04-06";
        var date = DateOnly.Parse(day);
        var admin = await Login(fixture.Client(), "admin");
        var published = await Machine(admin, "Solário público " + Suffix(), 5, true);
        var service = await MachineService(admin, "Sessão pública 20 " + Suffix(), published);
        var hidden = await Machine(admin, "Solário interno " + Suffix(), 0);
        var hiddenService = await MachineService(admin, "Sessão interna " + Suffix(), hidden);
        var broken = await Machine(admin, "Solário avariado " + Suffix(), 0, true, true);
        var practitioner = await FixtureStaffProvisioning.PractitionerAsync(fixture, "Profissional público");
        var hours = await Send(
            admin,
            HttpMethod.Put,
            $"/api/practitioners/{practitioner}/availability",
            new AvailabilityDefinition(true, [new WeeklyWindow((int)date.DayOfWeek, 9 * 60, 18 * 60)], [], 0)
        );
        Assert.True(hours.StatusCode == HttpStatusCode.OK, await hours.Content.ReadAsStringAsync());
        const string slug = "solarios-quadro";
        var settings = await Send(
            admin,
            HttpMethod.Put,
            "/api/online-booking/settings",
            new SaveOnlineBookingSettings(
                true,
                slug,
                0,
                30,
                [service, hiddenService],
                null,
                await SettingsVersion(admin)
            )
        );
        Assert.True(settings.StatusCode == HttpStatusCode.OK, await settings.Content.ReadAsStringAsync());
        var patient = await Patient(admin, "Carla Fictícia Pública");
        var booked = await Book(admin, practitioner, patient, service, $"{day}T10:00:00+00:00");

        var visitor = ClockClient(At(day, "10:22"));
        var response = await visitor.GetAsync($"/api/public/booking/{slug}/equipment-availability");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var raw = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Carla", raw);
        Assert.DoesNotContain(booked.ToString(), raw);
        Assert.DoesNotContain(practitioner.ToString(), raw);
        var items = JsonSerializer.Deserialize<JsonElement>(raw).EnumerateArray().ToList();
        Assert.All(
            items,
            item =>
                Assert.Equal(
                    ["equipmentId", "imageUrl", "inMaintenance", "name", "nextFreeStartsAtUtc", "serviceId"],
                    item.EnumerateObject().Select(x => x.Name).Order(StringComparer.Ordinal)
                )
        );
        Assert.DoesNotContain(items, x => x.GetProperty("equipmentId").GetGuid() == hidden);
        var open = Assert.Single(items, x => x.GetProperty("equipmentId").GetGuid() == published);
        // 10:00–10:20 plus 5 min cleanup; public slots start on the quarter hour.
        Assert.Equal(At(day, "10:30"), open.GetProperty("nextFreeStartsAtUtc").GetDateTimeOffset());
        Assert.Equal(service, open.GetProperty("serviceId").GetGuid());
        var maintenance = Assert.Single(items, x => x.GetProperty("equipmentId").GetGuid() == broken);
        Assert.True(maintenance.GetProperty("inMaintenance").GetBoolean());
        Assert.Equal(JsonValueKind.Null, maintenance.GetProperty("nextFreeStartsAtUtc").ValueKind);

        var unknown = await visitor.GetAsync(
            "/api/public/booking/endereco-inexistente/equipment-availability"
        );
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [PostgresFact]
    public async Task Public_equipment_availability_searches_up_to_seven_days_ahead_without_leaking_clients()
    {
        var admin = await Login(fixture.Client(), "admin");
        // 2030-09-09 is Monday; practitioner only works on Wednesday (day +2), so today has no slots.
        var today = new DateOnly(2030, 9, 9);
        var wednesday = today.AddDays(2);
        var published = await Machine(admin, "Solário 7 dias " + Suffix(), 5, true);
        var service = await MachineService(admin, "Sessão 7 dias " + Suffix(), published);
        var practitioner = await FixtureStaffProvisioning.PractitionerAsync(fixture, "Profissional 7 dias");
        var hours = await Send(
            admin,
            HttpMethod.Put,
            $"/api/practitioners/{practitioner}/availability",
            new AvailabilityDefinition(
                true,
                [new WeeklyWindow((int)wednesday.DayOfWeek, 9 * 60, 12 * 60)],
                [],
                0
            )
        );
        Assert.True(hours.StatusCode == HttpStatusCode.OK, await hours.Content.ReadAsStringAsync());
        const string slug = "solarios-sete-dias";
        var settings = await Send(
            admin,
            HttpMethod.Put,
            "/api/online-booking/settings",
            new SaveOnlineBookingSettings(true, slug, 0, 30, [service], null, await SettingsVersion(admin))
        );
        Assert.True(settings.StatusCode == HttpStatusCode.OK, await settings.Content.ReadAsStringAsync());

        var visitor = ClockClient(At(today.ToString("yyyy-MM-dd"), "10:00"));
        var response = await visitor.GetAsync($"/api/public/booking/{slug}/equipment-availability");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var items = JsonSerializer
            .Deserialize<JsonElement>(await response.Content.ReadAsStringAsync())
            .EnumerateArray()
            .ToList();
        var item = Assert.Single(items, x => x.GetProperty("equipmentId").GetGuid() == published);
        var nextFree = item.GetProperty("nextFreeStartsAtUtc").GetDateTimeOffset();
        // Published hours are local: Lisbon's 09:00 in September is 08:00 UTC.
        Assert.Equal(At(wednesday.ToString("yyyy-MM-dd"), "08:00"), nextFree);
        var localStart = TimeZoneInfo.ConvertTime(
            nextFree,
            TimeZoneInfo.FindSystemTimeZoneById("Europe/Lisbon")
        );
        Assert.Equal(wednesday, DateOnly.FromDateTime(localStart.DateTime));
        Assert.Equal(new TimeOnly(9, 0), TimeOnly.FromDateTime(localStart.DateTime));
        Assert.Equal(service, item.GetProperty("serviceId").GetGuid());
    }

    [PostgresFact]
    public async Task Public_equipment_availability_is_cached_per_clinic_for_sixty_seconds()
    {
        var admin = await Login(fixture.Client(), "admin");
        var machine = await Machine(admin, "Solário cache " + Suffix(), cleanup: 0, published: true);
        var service = await MachineService(admin, "Sessão cache 20 " + Suffix(), machine);
        var practitioner = await FixtureStaffProvisioning.PractitionerAsync(fixture, "Profissional cache");
        var hours = await Send(
            admin,
            HttpMethod.Put,
            $"/api/practitioners/{practitioner}/availability",
            new AvailabilityDefinition(true, [new WeeklyWindow(6, 9 * 60, 12 * 60)], [], 0)
        );
        Assert.True(hours.StatusCode == HttpStatusCode.OK, await hours.Content.ReadAsStringAsync());
        var slug = "cache-" + Suffix();
        var settings = await Send(
            admin,
            HttpMethod.Put,
            "/api/online-booking/settings",
            new SaveOnlineBookingSettings(true, slug, 0, 30, [service], null, await SettingsVersion(admin))
        );
        Assert.True(settings.StatusCode == HttpStatusCode.OK, await settings.Content.ReadAsStringAsync());
        var otherSlug = await SeedSecondBookingClinicAsync();

        var cache = new TestMemoryCache();
        using var host = fixture.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IMemoryCache>();
                services.AddSingleton<IMemoryCache>(cache);
            })
        );
        using var visitor = host.CreateClient(
            new() { BaseAddress = new("https://localhost"), AllowAutoRedirect = false }
        );

        var first = await visitor.GetFromJsonAsync<JsonElement>(
            $"/api/public/booking/{slug}/equipment-availability"
        );
        Assert.Contains(first.EnumerateArray(), x => x.GetProperty("equipmentId").GetGuid() == machine);

        // Unpublishing does not reach the warm cache: the machine stays listed until expiry.
        var current = Assert.Single(
            (await admin.GetFromJsonAsync<JsonElement>("/api/equipment")).EnumerateArray(),
            x => x.GetProperty("id").GetGuid() == machine
        );
        var unpublished = await Send(
            admin,
            HttpMethod.Put,
            $"/api/equipment/{machine}",
            new
            {
                name = current.GetProperty("name").GetString(),
                active = true,
                version = current.GetProperty("version").GetInt32(),
                published = false,
            }
        );
        Assert.True(
            unpublished.StatusCode == HttpStatusCode.OK,
            await unpublished.Content.ReadAsStringAsync()
        );

        var warm = await visitor.GetFromJsonAsync<JsonElement>(
            $"/api/public/booking/{slug}/equipment-availability"
        );
        Assert.Contains(warm.EnumerateArray(), x => x.GetProperty("equipmentId").GetGuid() == machine);

        // The cache is keyed per clinic: another establishment neither evicts nor leaks entries.
        var other = await visitor.GetFromJsonAsync<JsonElement>(
            $"/api/public/booking/{otherSlug}/equipment-availability"
        );
        Assert.Empty(other.EnumerateArray());
        var warmAgain = await visitor.GetFromJsonAsync<JsonElement>(
            $"/api/public/booking/{slug}/equipment-availability"
        );
        Assert.Contains(warmAgain.EnumerateArray(), x => x.GetProperty("equipmentId").GetGuid() == machine);

        cache.UtcNow = cache.UtcNow.AddSeconds(61);
        var expired = await visitor.GetFromJsonAsync<JsonElement>(
            $"/api/public/booking/{slug}/equipment-availability"
        );
        Assert.DoesNotContain(
            expired.EnumerateArray(),
            x => x.GetProperty("equipmentId").GetGuid() == machine
        );
    }

    private async Task<string> SeedSecondBookingClinicAsync()
    {
        var clinicId = Guid.NewGuid();
        var slug = "outra-" + Suffix();
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var organization = await db
            .ClinicOrganizations.Where(x => x.ClinicId == fixture.ClinicId)
            .Select(x => x.OrganizationId)
            .SingleAsync();
        db.Clinics.Add(new Clinic(clinicId, "Outra loja", "Europe/Lisbon"));
        db.ClinicOrganizations.Add(new ClinicOrganization(clinicId, organization));
        var service = new Service(clinicId, "Consulta", 30, 20);
        var settings = new OnlineBookingSettings(clinicId, slug);
        settings.Update(true, slug, 0, 180, [service.Id], null);
        db.AddRange(service, settings);
        await db.SaveChangesAsync();
        return slug;
    }

    private static async Task<int> SettingsVersion(HttpClient client)
    {
        // Scenarios share the fixture's clinic, so settings may already exist.
        var response = await client.GetAsync("/api/online-booking/settings");
        if (response.StatusCode == HttpStatusCode.NoContent)
        {
            return 0;
        }

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<OnlineBookingSettingsView>())!.Version;
    }

    private HttpClient ClockClient(DateTimeOffset now)
    {
        return fixture
            .Factory.WithWebHostBuilder(builder =>
                builder.ConfigureTestServices(services =>
                    services.AddSingleton<TimeProvider>(new FixedClock(now))
                )
            )
            .CreateClient(
                new WebApplicationFactoryClientOptions
                {
                    BaseAddress = new Uri("https://localhost"),
                    AllowAutoRedirect = false,
                }
            );
    }

    private static DateTimeOffset At(string day, string time)
    {
        return DateTimeOffset.Parse($"{day}T{time}:00+00:00");
    }

    private static string Suffix()
    {
        return Guid.NewGuid().ToString("N")[..6];
    }

    private static JsonElement Item(JsonElement board, Guid id)
    {
        return Assert.Single(
            board.GetProperty("items").EnumerateArray(),
            x => x.GetProperty("id").GetGuid() == id
        );
    }

    private async Task<HttpClient> Login(HttpClient client, string username)
    {
        var login = await Send(
            client,
            HttpMethod.Post,
            "/api/auth/login",
            new { username, password = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        return client;
    }

    private static async Task<Guid> Machine(
        HttpClient client,
        string name,
        int cleanup,
        bool published = false,
        bool maintenance = false
    )
    {
        return await Created(
            await Send(
                client,
                HttpMethod.Post,
                "/api/equipment",
                new
                {
                    name,
                    cleanupMinutes = cleanup,
                    published,
                    inMaintenance = maintenance,
                }
            )
        );
    }

    private static async Task<Guid> MachineService(HttpClient client, string name, Guid machine)
    {
        return await Created(
            await Send(
                client,
                HttpMethod.Post,
                "/api/services",
                new
                {
                    name,
                    durationMinutes = 20,
                    price = 15,
                    equipmentId = machine,
                    occupiesPractitioner = false,
                }
            )
        );
    }

    private static async Task<Guid> Patient(HttpClient client, string name)
    {
        return await Created(await Send(client, HttpMethod.Post, "/api/patients", new { name }));
    }

    private static async Task<Guid> Book(
        HttpClient client,
        Guid practitioner,
        Guid patient,
        Guid service,
        string startsAt
    )
    {
        return await Created(
            await Send(
                client,
                HttpMethod.Post,
                "/api/appointments",
                new
                {
                    patientId = patient,
                    serviceId = service,
                    practitionerId = practitioner,
                    startsAt,
                },
                Guid.NewGuid().ToString()
            )
        );
    }

    private async Task<Guid> SeedForeignEquipment()
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var organization = await db
            .ClinicOrganizations.Where(x => x.ClinicId == fixture.ClinicId)
            .Select(x => x.OrganizationId)
            .SingleAsync();
        var foreign = new Clinic(Guid.NewGuid(), "Gabinete quadro B");
        var machine = new Equipment(foreign.Id, "Máquina estrangeira");
        db.AddRange(foreign, new ClinicOrganization(foreign.Id, organization));
        db.Equipment.Add(machine);
        await db.SaveChangesAsync();
        return machine.Id;
    }

    private static async Task<Guid> Created(HttpResponseMessage response)
    {
        Assert.True(
            response.StatusCode == HttpStatusCode.Created,
            await response.Content.ReadAsStringAsync()
        );
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<HttpResponseMessage> Send(
        HttpClient client,
        HttpMethod method,
        string url,
        object? body,
        string? key = null
    )
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        var request = new HttpRequestMessage(method, url)
        {
            Content = body is null ? null : JsonContent.Create(body),
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        if (key is not null)
        {
            request.Headers.Add("Idempotency-Key", key);
        }

        return await client.SendAsync(request);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()
        {
            return now;
        }
    }
}
