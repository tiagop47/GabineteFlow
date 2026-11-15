using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;

namespace GabineteFlow.Api.Integration.Tests;

// A service may require one specific machine. Two practitioners free at the same time must not both use it:
// manual booking, reschedule, online approval and slot search all honour the machine, and the database
// constraint is the final arbiter under concurrency.
public sealed class EquipmentConflictTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string Busy = "A máquina deste serviço já está ocupada neste horário.";
    private const string Inactive =
        "A máquina deste serviço está desativada. Escolha outro horário ou serviço.";

    [PostgresFact]
    public async Task Machine_is_shared_by_practitioners_and_never_double_booked()
    {
        var s = await Seed("2032-03-01");
        var first = await Book(s, s.Practitioners[0], s.Patients[0], s.MachineService, "10:00");
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        var clash = await Book(s, s.Practitioners[1], s.Patients[1], s.MachineService, "10:15");
        Assert.Equal(HttpStatusCode.Conflict, clash.StatusCode);
        Assert.Contains(Busy, await clash.Content.ReadAsStringAsync());

        // The same practitioner and hour remain usable for a service without the machine.
        var plain = await Book(s, s.Practitioners[1], s.Patients[1], s.PlainService, "10:15");
        Assert.Equal(HttpStatusCode.Created, plain.StatusCode);

        // Back-to-back use is allowed: ranges are half-open and there is no cleaning time.
        var next = await Book(s, s.Practitioners[2], s.Patients[2], s.MachineService, "10:30");
        Assert.Equal(HttpStatusCode.Created, next.StatusCode);
    }

    [PostgresFact]
    public async Task Slot_search_offers_only_times_where_practitioner_and_machine_are_both_free()
    {
        var s = await Seed("2032-03-02");
        Assert.Equal(
            HttpStatusCode.Created,
            (await Book(s, s.Practitioners[0], s.Patients[0], s.MachineService, "10:00")).StatusCode
        );
        var machine = await Starts(s, s.Practitioners[1], s.MachineService);
        var plain = await Starts(s, s.Practitioners[1], s.PlainService);

        Assert.DoesNotContain(At(s.Day, "10:00"), machine);
        Assert.DoesNotContain(At(s.Day, "09:45"), machine);
        Assert.Contains(At(s.Day, "10:30"), machine);
        Assert.Contains(At(s.Day, "09:30"), machine);
        Assert.Contains(At(s.Day, "10:00"), plain);
    }

    [PostgresFact]
    public async Task Reschedule_into_an_occupied_machine_is_refused_and_cancelling_frees_it()
    {
        var s = await Seed("2032-03-03");
        var holder = await Read(await Book(s, s.Practitioners[0], s.Patients[0], s.MachineService, "10:00"));
        var mover = await Read(await Book(s, s.Practitioners[1], s.Patients[1], s.MachineService, "12:00"));

        var moved = await Send(
            s.Client,
            HttpMethod.Post,
            $"/api/appointments/{mover.Id}/reschedule",
            new { startsAt = At(s.Day, "10:15"), durationMinutes = 30 },
            version: mover.Version
        );
        Assert.Equal(HttpStatusCode.Conflict, moved.StatusCode);
        Assert.Contains(Busy, await moved.Content.ReadAsStringAsync());

        var cancelled = await Send(
            s.Client,
            HttpMethod.Post,
            $"/api/appointments/{holder.Id}/cancel",
            null,
            version: holder.Version
        );
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        var retried = await Send(
            s.Client,
            HttpMethod.Post,
            $"/api/appointments/{mover.Id}/reschedule",
            new { startsAt = At(s.Day, "10:15"), durationMinutes = 30 },
            version: mover.Version
        );
        Assert.Equal(HttpStatusCode.OK, retried.StatusCode);
    }

    [PostgresFact]
    public async Task Concurrent_bookings_of_one_machine_leave_exactly_one_winner_and_no_server_error()
    {
        var s = await Seed("2032-03-04", practitioners: 6, patients: 6);
        var responses = await Task.WhenAll(
            Enumerable
                .Range(0, 6)
                .Select(i => Book(s, s.Practitioners[i], s.Patients[i], s.MachineService, "11:00"))
        );
        Assert.Single(responses, x => x.StatusCode == HttpStatusCode.Created);
        Assert.All(
            responses.Where(x => x.StatusCode != HttpStatusCode.Created),
            x => Assert.Equal(HttpStatusCode.Conflict, x.StatusCode)
        );
        Assert.Equal(0, await Overlaps());
    }

    [PostgresFact]
    public async Task Deactivated_machine_blocks_new_use_but_keeps_existing_bookings()
    {
        var s = await Seed("2032-03-05");
        var kept = await Read(await Book(s, s.Practitioners[0], s.Patients[0], s.MachineService, "09:00"));
        var machine = (await s.Client.GetFromJsonAsync<JsonElement>("/api/equipment"))
            .EnumerateArray()
            .Single(x => x.GetProperty("id").GetGuid() == s.Machine);
        var off = await Send(
            s.Client,
            HttpMethod.Put,
            $"/api/equipment/{s.Machine}",
            new
            {
                name = machine.GetProperty("name").GetString(),
                active = false,
                version = machine.GetProperty("version").GetInt32(),
            }
        );
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);

        var refused = await Book(s, s.Practitioners[1], s.Patients[1], s.MachineService, "14:00");
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains(Inactive, await refused.Content.ReadAsStringAsync());
        Assert.Empty(await Starts(s, s.Practitioners[1], s.MachineService));

        var newService = await Send(
            s.Client,
            HttpMethod.Post,
            "/api/services",
            new
            {
                name = "Com máquina desativada",
                durationMinutes = 30,
                price = 10,
                equipmentId = s.Machine,
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, newService.StatusCode);

        var existing = await s.Client.GetFromJsonAsync<JsonElement>($"/api/appointments/{kept.Id}");
        Assert.Equal("Scheduled", existing.GetProperty("appointment").GetProperty("status").GetString());
    }

    [PostgresFact]
    public async Task Machine_names_are_unique_per_clinic_and_updates_need_the_current_version()
    {
        var s = await Seed("2032-03-06");
        var duplicate = await Send(s.Client, HttpMethod.Post, "/api/equipment", new { name = s.MachineName });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        var stale = await Send(
            s.Client,
            HttpMethod.Put,
            $"/api/equipment/{s.Machine}",
            new
            {
                name = "Outro nome",
                active = true,
                version = 99,
            }
        );
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
    }

    [PostgresFact]
    public async Task Saving_a_service_without_the_field_keeps_its_machine_and_null_removes_it()
    {
        var s = await Seed("2032-03-07");
        async Task<JsonElement> Current() =>
            (await s.Client.GetFromJsonAsync<JsonElement>("/api/services"))
                .EnumerateArray()
                .Single(x => x.GetProperty("id").GetGuid() == s.MachineService);
        var before = await Current();
        var kept = await Send(
            s.Client,
            HttpMethod.Put,
            $"/api/services/{s.MachineService}",
            new
            {
                name = "Laser renomeado",
                durationMinutes = 30,
                price = 45,
                typeId = (Guid?)null,
                version = before.GetProperty("version").GetInt32(),
            }
        );
        Assert.Equal(HttpStatusCode.OK, kept.StatusCode);
        Assert.Equal(s.Machine, (await Current()).GetProperty("equipmentId").GetGuid());

        var removed = await Send(
            s.Client,
            HttpMethod.Put,
            $"/api/services/{s.MachineService}",
            new
            {
                name = "Laser renomeado",
                durationMinutes = 30,
                price = 45,
                typeId = (Guid?)null,
                version = (await Current()).GetProperty("version").GetInt32(),
                equipmentId = (Guid?)null,
            }
        );
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await Current()).GetProperty("equipmentId").ValueKind);
    }

    private sealed record Setup(
        HttpClient Client,
        string Day,
        Guid Machine,
        string MachineName,
        Guid MachineService,
        Guid PlainService,
        Guid[] Practitioners,
        Guid[] Patients
    );

    private sealed record Booking(Guid Id, int Version);

    private async Task<Setup> Seed(string day, int practitioners = 3, int patients = 3)
    {
        var client = fixture.Client();
        var login = await Send(
            client,
            HttpMethod.Post,
            "/api/auth/login",
            new { username = "admin", password = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        var name = "Laser " + Guid.NewGuid().ToString("N")[..6];
        var machine = await Created(await Send(client, HttpMethod.Post, "/api/equipment", new { name }));
        var machineService = await Created(
            await Send(
                client,
                HttpMethod.Post,
                "/api/services",
                new
                {
                    name = "Depilação laser " + day,
                    durationMinutes = 30,
                    price = 40,
                    equipmentId = machine,
                }
            )
        );
        var plainService = await Created(
            await Send(
                client,
                HttpMethod.Post,
                "/api/services",
                new
                {
                    name = "Consulta " + day,
                    durationMinutes = 30,
                    price = 20,
                }
            )
        );
        var people = new Guid[practitioners];
        for (var i = 0; i < practitioners; i++)
            people[i] = await FixtureStaffProvisioning.PractitionerAsync(fixture, $"Profissional {day} {i}");
        var clients = new Guid[patients];
        for (var i = 0; i < patients; i++)
            clients[i] = await Created(
                await Send(client, HttpMethod.Post, "/api/patients", new { name = $"Paciente {day} {i}" })
            );
        return new(client, day, machine, name, machineService, plainService, people, clients);
    }

    private static string At(string day, string time) => $"{day}T{time}:00+00:00";

    private static Task<HttpResponseMessage> Book(
        Setup s,
        Guid practitioner,
        Guid patient,
        Guid service,
        string time
    ) =>
        Send(
            s.Client,
            HttpMethod.Post,
            "/api/appointments",
            new
            {
                patientId = patient,
                serviceId = service,
                practitionerId = practitioner,
                startsAt = At(s.Day, time),
            },
            key: Guid.NewGuid().ToString()
        );

    private static async Task<HashSet<string>> Starts(Setup s, Guid practitioner, Guid service)
    {
        var result = await s.Client.GetFromJsonAsync<JsonElement>(
            $"/api/availability/slots?practitionerId={practitioner}&serviceId={service}"
                + $"&from={Uri.EscapeDataString(At(s.Day, "08:00"))}&to={Uri.EscapeDataString(At(s.Day, "18:00"))}"
        );
        return result
            .GetProperty("items")
            .EnumerateArray()
            .Select(x =>
                At(s.Day, x.GetProperty("startsAt").GetDateTimeOffset().ToUniversalTime().ToString("HH:mm"))
            )
            .ToHashSet();
    }

    private async Task<long> Overlaps()
    {
        await using var connection = new NpgsqlConnection(fixture.Connection);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT count(*) FROM "Appointments" a JOIN "Appointments" b ON a."Id" < b."Id"
            WHERE a."EquipmentId" IS NOT NULL AND a."ClinicId" = b."ClinicId" AND a."EquipmentId" = b."EquipmentId"
              AND NOT a."PendingApproval" AND NOT b."PendingApproval"
              AND a."Status" IN ('Scheduled','Confirmed','Completed') AND b."Status" IN ('Scheduled','Confirmed','Completed')
              AND tstzrange(a."StartsAt", a."EndsAt", '[)') && tstzrange(b."StartsAt", b."EndsAt", '[)')
            """,
            connection
        );
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<Booking> Read(HttpResponseMessage response)
    {
        Assert.True(
            response.StatusCode == HttpStatusCode.Created,
            await response.Content.ReadAsStringAsync()
        );
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return new(body.GetProperty("id").GetGuid(), body.GetProperty("version").GetInt32());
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
        string? key = null,
        int? version = null
    )
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        var request = new HttpRequestMessage(method, url)
        {
            Content = body is null ? null : JsonContent.Create(body),
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        if (key is not null)
            request.Headers.Add("Idempotency-Key", key);
        if (version is not null)
            request.Headers.Add("If-Match", $"\"{version}\"");
        return await client.SendAsync(request);
    }
}
