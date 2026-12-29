using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

// Business rule: a time slot is only exclusive per practitioner (and per linked staff member / patient),
// never per hour. Different professionals must be able to see clients at exactly the same time.
public sealed class AgendaConcurrencyTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const int Professionals = 6;

    [PostgresFact]
    public async Task Different_practitioners_book_the_same_time_in_parallel_without_blocking_each_other()
    {
        var (client, service, practitioners, patients) = await Seed(Professionals, Professionals);
        var start = "2031-03-03T10:00:00Z";
        var results = await Task.WhenAll(
            practitioners.Select((practitioner, i) => Book(client, patients[i], service, practitioner, start))
        );
        Assert.All(results, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        Assert.Equal(Professionals, await CountAt(start));
    }

    [PostgresFact]
    public async Task Different_staff_members_book_the_same_time_in_parallel_and_one_staff_member_cannot_double_book()
    {
        var (client, service, practitioners, patients) = await Seed(4, 5);
        await LinkToStaff(practitioners);

        // Sequential: the application-level staff check runs after the first booking is committed.
        var sequential = "2031-03-04T09:00:00Z";
        using (var first = await Book(client, patients[0], service, practitioners[0], sequential))
        {
            Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        }

        using (var second = await Book(client, patients[1], service, practitioners[1], sequential))
        {
            Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        }

        // Parallel: only the database exclusion constraints decide.
        var start = "2031-03-04T10:00:00Z";
        var parallel = await Task.WhenAll(
            Book(client, patients[2], service, practitioners[2], start),
            Book(client, patients[3], service, practitioners[3], start)
        );
        Assert.All(parallel, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));

        using var sameStaff = await Book(client, patients[4], service, practitioners[2], start);
        Assert.Equal(HttpStatusCode.Conflict, sameStaff.StatusCode);
        Assert.Equal(2, await CountAt(sequential));
        Assert.Equal(2, await CountAt(start));
    }

    [PostgresFact]
    public async Task Same_practitioner_has_exactly_one_winner_while_other_practitioners_keep_the_slot_free()
    {
        var (client, service, practitioners, patients) = await Seed(2, Professionals);
        var start = "2031-03-05T10:00:00Z";
        var contested = await Task.WhenAll(
            patients
                .Take(Professionals - 1)
                .Select(patient => Book(client, patient, service, practitioners[0], start))
        );
        Assert.Single(contested, r => r.StatusCode == HttpStatusCode.Created);
        Assert.All(
            contested.Where(r => r.StatusCode != HttpStatusCode.Created),
            r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode)
        );

        using var other = await Book(client, patients[^1], service, practitioners[1], start);
        Assert.Equal(HttpStatusCode.Created, other.StatusCode);
        Assert.Equal(2, await CountAt(start));
    }

    private async Task<(HttpClient Client, Guid Service, Guid[] Practitioners, Guid[] Patients)> Seed(
        int practitioners,
        int patients
    )
    {
        var client = fixture.Client();
        Assert.Equal(
            HttpStatusCode.NoContent,
            (
                await Send(client, "/api/auth/login", new { username = "admin", password = fixture.Password })
            ).StatusCode
        );
        var marker = Guid.NewGuid().ToString("N")[..8];
        var service = await Created(
            await Send(
                client,
                "/api/services",
                new
                {
                    name = $"Consulta {marker}",
                    durationMinutes = 45,
                    price = 30,
                }
            )
        );
        var people = new Guid[practitioners];
        for (var i = 0; i < practitioners; i++)
        {
            people[i] = await FixtureStaffProvisioning.PractitionerAsync(
                fixture,
                $"Profissional {i} {marker}"
            );
        }

        var clients = new Guid[patients];
        for (var i = 0; i < patients; i++)
        {
            clients[i] = await Created(
                await Send(client, "/api/patients", new { name = $"Paciente {i} {marker}" })
            );
        }

        return (client, service, people, clients);
    }

    // Each practitioner becomes a distinct staff member, the path used by real teams (staff overlap + travel buffer).
    private async Task LinkToStaff(Guid[] practitioners)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var organization = await db
            .ClinicOrganizations.Where(x => x.ClinicId == fixture.ClinicId)
            .Select(x => x.OrganizationId)
            .SingleAsync();
        await db
            .PractitionerStaffLinks.Where(x => practitioners.Contains(x.PractitionerId))
            .ExecuteDeleteAsync();
        foreach (var practitioner in practitioners)
        {
            var user = new AppUser
            {
                UserName = "staff-" + Guid.NewGuid().ToString("N"),
                ClinicId = fixture.ClinicId,
            };
            var staff = new StaffMember(organization, user.Id, "Colaborador " + practitioner.ToString()[..4]);
            db.AddRange(
                user,
                staff,
                new PractitionerStaffLink(fixture.ClinicId, practitioner, organization, staff.Id)
            );
        }

        await db.SaveChangesAsync();
    }

    private async Task<int> CountAt(string start)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var instant = DateTimeOffset.Parse(start);
        return await db.Appointments.CountAsync(x => x.StartsAt == instant);
    }

    private static Task<HttpResponseMessage> Book(
        HttpClient client,
        Guid patient,
        Guid service,
        Guid practitioner,
        string start
    )
    {
        return Send(
            client,
            "/api/appointments",
            new
            {
                patientId = patient,
                serviceId = service,
                practitionerId = practitioner,
                startsAt = start,
            },
            Guid.NewGuid().ToString()
        );
    }

    private static async Task<HttpResponseMessage> Send(
        HttpClient client,
        string url,
        object body,
        string? key = null
    )
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        if (key is not null)
        {
            request.Headers.Add("Idempotency-Key", key);
        }

        return await client.SendAsync(request);
    }

    private static async Task<Guid> Created(HttpResponseMessage response)
    {
        Assert.True(
            response.StatusCode == HttpStatusCode.Created,
            await response.Content.ReadAsStringAsync()
        );
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }
}
