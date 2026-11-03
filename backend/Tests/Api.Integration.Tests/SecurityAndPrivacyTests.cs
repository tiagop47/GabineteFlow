using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

// Browser hardening, audited clinical reads, GDPR export/erasure and retention of technical rows.
public sealed class SecurityAndPrivacyTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public async Task Anonymization_removes_xd_links_in_all_organization_workspaces_and_blocks_reidentification()
    {
        var (client, service, practitioner) = await Seed();
        using var ownedClient = client;
        var patientId = await Created(
            await Send(client, HttpMethod.Post, "/api/patients/import-from-xd", new { customerId = 123 })
        );
        Guid otherPatient;
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var org = await db
                .ClinicOrganizations.Where(x => x.ClinicId == fixture.ClinicId)
                .Select(x => x.OrganizationId)
                .SingleAsync();
            var secondClinic = new Clinic(Guid.NewGuid(), "Second workspace");
            db.Clinics.Add(secondClinic);
            db.ClinicOrganizations.Add(new ClinicOrganization(secondClinic.Id, org));
            db.CustomerReferences.Add(
                new ExternalCustomerReference(
                    secondClinic.Id,
                    patientId,
                    fixture.Xd.ConnectionId,
                    123,
                    "key-123",
                    DateTimeOffset.UtcNow
                )
            );
            var other = new Patient(org, "Other patient", DateTimeOffset.UtcNow);
            otherPatient = other.Id;
            db.Patients.Add(other);
            db.CustomerReferences.Add(
                new ExternalCustomerReference(
                    fixture.ClinicId,
                    other.Id,
                    fixture.Xd.ConnectionId,
                    124,
                    "key-124",
                    DateTimeOffset.UtcNow
                )
            );
            await db.SaveChangesAsync();
        }
        var appointmentId = await Created(
            await Send(
                client,
                HttpMethod.Post,
                "/api/appointments",
                new
                {
                    patientId,
                    serviceId = service,
                    practitionerId = practitioner,
                    startsAt = DateTimeOffset.UtcNow.AddDays(-2).ToString("O"),
                },
                Guid.NewGuid().ToString()
            )
        );
        var before = await client.GetFromJsonAsync<JsonElement>(
            $"/api/appointments/{appointmentId}?enrichXd=true"
        );
        Assert.Equal("Available", before.GetProperty("xd").GetProperty("status").GetString());
        Assert.Equal(
            "Paciente teste XD",
            before.GetProperty("xd").GetProperty("customer").GetProperty("name").GetString()
        );
        using var erased = await Send(
            client,
            HttpMethod.Post,
            $"/api/patients/{patientId}/anonymize",
            new { confirmName = "Paciente teste XD", version = 1 }
        );
        Assert.Equal(HttpStatusCode.NoContent, erased.StatusCode);
        var after = await client.GetFromJsonAsync<JsonElement>(
            $"/api/appointments/{appointmentId}?enrichXd=true"
        );
        Assert.Equal(JsonValueKind.Null, after.GetProperty("xd").GetProperty("customer").ValueKind);
        Assert.Equal(
            "Paciente anonimizado",
            after.GetProperty("appointment").GetProperty("patientName").GetString()
        );
        using var edit = await Send(
            client,
            HttpMethod.Put,
            $"/api/patients/{patientId}",
            new { name = "Reidentified", version = 2 }
        );
        Assert.Equal(HttpStatusCode.BadRequest, edit.StatusCode);
        await using var verification = fixture.Factory.Services.CreateAsyncScope();
        var stored = verification.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.True((await stored.Patients.AsNoTracking().SingleAsync(x => x.Id == patientId)).IsAnonymized);
        Assert.Equal(0, await stored.CustomerReferences.CountAsync(x => x.PatientId == patientId));
        Assert.Equal(1, await stored.CustomerReferences.CountAsync(x => x.PatientId == otherPatient));

        // The XD still holds this person: a new import must not bring the record back.
        var erasedCustomer = Assert.Single(await stored.ErasedXdCustomers.AsNoTracking().ToListAsync());
        Assert.Equal(
            (fixture.Xd.ConnectionId, 123),
            (erasedCustomer.ConnectionId, erasedCustomer.CustomerId)
        );
        using var reimport = await Send(
            client,
            HttpMethod.Post,
            "/api/patients/import-from-xd",
            new { customerId = 123 }
        );
        Assert.Equal(HttpStatusCode.Conflict, reimport.StatusCode);
        var patients = await stored.Patients.CountAsync();
        using var sync = await Send(client, HttpMethod.Post, "/api/integrations/xd/sync", new { });
        Assert.Equal(HttpStatusCode.OK, sync.StatusCode);
        Assert.False(await stored.Patients.AsNoTracking().AnyAsync(x => x.Name == "Paciente teste XD"));
        Assert.Equal(patients, await stored.Patients.CountAsync());
    }

    [PostgresFact]
    public async Task Responses_forbid_framing_foreign_scripts_and_sniffing()
    {
        using var client = fixture.Client();
        using var response = await client.GetAsync("/api/auth/csrf");
        var csp = response.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("frame-ancestors 'none'", csp);
        Assert.Contains("script-src 'self';", csp);
        Assert.Contains("object-src 'none'", csp);
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Contains("camera=()", response.Headers.GetValues("Permissions-Policy").Single());
    }

    [PostgresFact]
    public async Task Clinical_reads_are_audited_and_a_patient_can_be_exported_then_anonymized_keeping_clinical_records()
    {
        var (client, service, practitioner) = await Seed();
        var name = "Rita Privacidade " + Guid.NewGuid().ToString("N")[..6];
        var patient = await Created(
            await Send(
                client,
                HttpMethod.Post,
                "/api/patients",
                new
                {
                    name,
                    email = "rita@example.invalid",
                    phone = "912000777",
                    taxNumber = "123456789",
                }
            )
        );
        await Created(
            await Send(
                client,
                HttpMethod.Post,
                $"/api/patients/{patient}/clinical-records",
                new
                {
                    practitionerId = practitioner,
                    type = "Consultation",
                    title = "Avaliação inicial",
                    notes = "Dor lombar.",
                }
            )
        );

        Assert.Equal(
            HttpStatusCode.OK,
            (await client.GetAsync($"/api/patients/{patient}/clinical-records")).StatusCode
        );
        Assert.Equal(1, await Audits("ClinicalRecord.Viewed", patient));

        using var export = await client.GetAsync($"/api/patients/{patient}/export");
        Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        Assert.Equal("attachment", export.Content.Headers.ContentDisposition?.DispositionType);
        var document = await export.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(name, document.GetProperty("patient").GetProperty("name").GetString());
        Assert.Equal(
            "Avaliação inicial",
            document.GetProperty("clinicalRecords")[0].GetProperty("title").GetString()
        );
        Assert.Equal(1, await Audits("Patient.Exported", patient));

        var version = document.GetProperty("patient").GetProperty("version").GetInt32();
        using var booked = await Send(
            client,
            HttpMethod.Post,
            "/api/appointments",
            new
            {
                patientId = patient,
                serviceId = service,
                practitionerId = practitioner,
                startsAt = "2031-06-02T10:00:00Z",
            },
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.Created, booked.StatusCode);
        using var upcoming = await Send(
            client,
            HttpMethod.Post,
            $"/api/patients/{patient}/anonymize",
            new { confirmName = name, version }
        );
        Assert.Equal(HttpStatusCode.Conflict, upcoming.StatusCode);
        await Sql($"UPDATE \"Appointments\" SET \"Status\" = 'Cancelled' WHERE \"PatientId\" = '{patient}'");

        using var wrongName = await Send(
            client,
            HttpMethod.Post,
            $"/api/patients/{patient}/anonymize",
            new { confirmName = "Outra pessoa", version }
        );
        Assert.Equal(HttpStatusCode.BadRequest, wrongName.StatusCode);
        using var anonymized = await Send(
            client,
            HttpMethod.Post,
            $"/api/patients/{patient}/anonymize",
            new { confirmName = name.ToUpperInvariant(), version }
        );
        Assert.Equal(HttpStatusCode.NoContent, anonymized.StatusCode);

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var stored = await db.Patients.AsNoTracking().SingleAsync(x => x.Id == patient);
        Assert.Equal(
            ("Paciente anonimizado", null, null, null, false),
            (stored.Name, stored.Email, stored.Phone, stored.TaxNumber, stored.Active)
        );
        Assert.Equal(1, await db.ClinicalRecords.CountAsync(x => x.PatientId == patient));
        Assert.Equal(1, await Audits("Patient.Anonymized", patient));
        // Repeating the request is harmless.
        using var again = await Send(
            client,
            HttpMethod.Post,
            $"/api/patients/{patient}/anonymize",
            new { confirmName = "x", version }
        );
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
    }

    [PostgresFact]
    public async Task Retention_removes_only_expired_idempotency_keys_and_finished_outbox_messages()
    {
        var (client, service, practitioner) = await Seed();
        var patient = await Created(
            await Send(
                client,
                HttpMethod.Post,
                "/api/patients",
                new { name = "Retenção " + Guid.NewGuid().ToString("N")[..6] }
            )
        );
        var key = Guid.NewGuid().ToString();
        using var booked = await Send(
            client,
            HttpMethod.Post,
            "/api/appointments",
            new
            {
                patientId = patient,
                serviceId = service,
                practitionerId = practitioner,
                startsAt = "2031-06-03T10:00:00Z",
            },
            key
        );
        Assert.Equal(HttpStatusCode.Created, booked.StatusCode);

        Guid delivered,
            pending,
            recent;
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var organization = await db
                .ClinicOrganizations.Where(x => x.ClinicId == fixture.ClinicId)
                .Select(x => x.OrganizationId)
                .SingleAsync();
            var old = OutboxMessage.Create(
                fixture.ClinicId,
                organization,
                "sms",
                "+351900000001",
                null,
                null,
                "x",
                "retention-" + Guid.NewGuid()
            );
            old.MarkDelivered("ext", DateTimeOffset.UtcNow);
            var waiting = OutboxMessage.Create(
                fixture.ClinicId,
                organization,
                "sms",
                "+351900000002",
                null,
                null,
                "x",
                "retention-" + Guid.NewGuid()
            );
            var fresh = OutboxMessage.Create(
                fixture.ClinicId,
                organization,
                "sms",
                "+351900000003",
                null,
                null,
                "x",
                "retention-" + Guid.NewGuid()
            );
            fresh.MarkDelivered("ext", DateTimeOffset.UtcNow);
            db.Set<OutboxMessage>().AddRange(old, waiting, fresh);
            await db.SaveChangesAsync();
            (delivered, pending, recent) = (old.Id, waiting.Id, fresh.Id);
        }
        await Sql(
            $"UPDATE communications.outbox_messages SET \"CreatedAt\" = now() - interval '400 days' WHERE \"Id\" IN ('{delivered}', '{pending}')"
        );
        await Sql(
            $"UPDATE \"IdempotencyRecords\" SET \"CreatedAt\" = now() - interval '40 days' WHERE \"Key\" = '{key}'"
        );

        var removed = await fixture
            .Factory.Services.GetRequiredService<DataRetentionService>()
            .RunOnceAsync(default);
        // Finished messages are cleaned by the communications module itself.
        var outbox = await fixture
            .Factory.Services.GetRequiredService<OutboxRetention>()
            .RunOnceAsync(default);
        Assert.True(removed.Idempotency >= 1 && outbox >= 1);
        Assert.Equal(0, removed.Audit);
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.False(await db.IdempotencyRecords.AnyAsync(x => x.Key == key));
            var left = await db.Set<OutboxMessage>()
                .Where(x => x.Id == delivered || x.Id == pending || x.Id == recent)
                .Select(x => x.Id)
                .ToListAsync();
            Assert.Equal(new[] { pending, recent }.Order(), left.Order());
        }
    }

    [Fact]
    public void Contacts_are_masked_in_logs()
    {
        Assert.Equal("***78", LogMask.Contact("+351 912 345 678"));
        Assert.Equal("j***@example.pt", LogMask.Contact("joana.silva@example.pt"));
        Assert.Equal("—", LogMask.Contact(null));
    }

    private async Task<(HttpClient Client, Guid Service, Guid Practitioner)> Seed()
    {
        var client = fixture.Client();
        using var login = await Send(
            client,
            HttpMethod.Post,
            "/api/auth/login",
            new { username = "admin", password = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        var marker = Guid.NewGuid().ToString("N")[..8];
        var service = await Created(
            await Send(
                client,
                HttpMethod.Post,
                "/api/services",
                new
                {
                    name = $"Consulta {marker}",
                    durationMinutes = 30,
                    price = 30,
                }
            )
        );
        var practitioner = await FixtureStaffProvisioning.PractitionerAsync(
            fixture,
            $"Profissional {marker}"
        );
        return (client, service, practitioner);
    }

    private async Task<int> Audits(string action, Guid resource)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.AuditEntries.CountAsync(x => x.Action == action && x.ResourceId == resource);
    }

    private async Task Sql(string statement)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        await scope
            .ServiceProvider.GetRequiredService<ApplicationDbContext>()
            .Database.ExecuteSqlRawAsync(statement);
    }

    private static async Task<HttpResponseMessage> Send(
        HttpClient client,
        HttpMethod method,
        string url,
        object body,
        string? key = null
    )
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        if (key is not null)
            request.Headers.Add("Idempotency-Key", key);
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
