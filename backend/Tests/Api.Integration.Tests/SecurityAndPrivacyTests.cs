using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

// Browser hardening, audited clinical reads, GDPR export/erasure and retention of technical rows.
public sealed class SecurityAndPrivacyTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public async Task Erasure_removes_message_copies_across_clinics_without_losing_delivery_evidence()
    {
        await using var host = fixture.Factory.WithWebHostBuilder(b =>
            b.UseSetting(
                "Communications:RecipientHashKey",
                "test-only-erasure-key-with-at-least-32-characters"
            )
        );
        using var client = host.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") }
        );
        var (_, service, practitioner) = await Seed(client);
        const string name = "Pessoa fictícia privacidade";
        var patient = await Created(
            await Send(
                client,
                HttpMethod.Post,
                "/api/patients",
                new
                {
                    name,
                    phone = "912000081",
                    email = "erasure@example.invalid",
                }
            )
        );
        var appointment = await Created(
            await Send(
                client,
                HttpMethod.Post,
                "/api/appointments",
                new
                {
                    patientId = patient,
                    serviceId = service,
                    practitionerId = practitioner,
                    startsAt = DateTimeOffset.UtcNow.AddDays(-2).ToString("O"),
                },
                Guid.NewGuid().ToString()
            )
        );
        var ids = new List<Guid>();
        Guid otherId;
        Guid processingId;
        Guid organization;
        await using (var seed = host.Services.CreateAsyncScope())
        {
            var db = seed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            organization = await db
                .ClinicOrganizations.Where(x => x.ClinicId == fixture.ClinicId)
                .Select(x => x.OrganizationId)
                .SingleAsync();
            var otherClinic = new Clinic(Guid.NewGuid(), "Gabinete de privacidade");
            db.Clinics.Add(otherClinic);
            db.ClinicOrganizations.Add(new ClinicOrganization(otherClinic.Id, organization));
            var pending = OutboxMessage.Create(
                fixture.ClinicId,
                organization,
                "sms",
                "+351912000081",
                name,
                null,
                "Consulta de " + name,
                Guid.NewGuid().ToString(),
                appointmentId: appointment
            );
            var delivered = OutboxMessage.Create(
                otherClinic.Id,
                organization,
                "sms",
                "+351912000081",
                name,
                null,
                "Parabéns " + name,
                Guid.NewGuid().ToString(),
                birthdayPatientId: patient
            );
            delivered.MarkDelivered("delivered-evidence", DateTimeOffset.UtcNow);
            var unknown = OutboxMessage.Create(
                fixture.ClinicId,
                organization,
                "email",
                "erasure@example.invalid",
                name,
                "Consulta de " + name,
                "Texto de " + name,
                Guid.NewGuid().ToString(),
                appointmentId: appointment
            );
            unknown.MarkUnknown("Falha com contacto erasure@example.invalid");
            var processing = OutboxMessage.Create(
                fixture.ClinicId,
                organization,
                "sms",
                "+351912000081",
                name,
                null,
                "Consulta de " + name,
                Guid.NewGuid().ToString(),
                appointmentId: appointment
            );
            processing.MarkProcessing();
            var unrelated = OutboxMessage.Create(
                fixture.ClinicId,
                organization,
                "sms",
                "+351912000081",
                "Outra pessoa",
                null,
                "Mensagem de outra pessoa",
                Guid.NewGuid().ToString()
            );
            db.AddRange(pending, delivered, unknown, processing, unrelated);
            await db.SaveChangesAsync();
            ids.AddRange([pending.Id, delivered.Id, unknown.Id, processing.Id]);
            processingId = processing.Id;
            otherId = unrelated.Id;
        }

        await using var staleScope = host.Services.CreateAsyncScope();
        var staleDb = staleScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var inFlight = await staleDb.Set<OutboxMessage>().SingleAsync(x => x.Id == processingId);

        using var erased = await Send(
            client,
            HttpMethod.Post,
            $"/api/patients/{patient}/anonymize",
            new { confirmName = name, version = 1 }
        );
        Assert.Equal(HttpStatusCode.NoContent, erased.StatusCode);
        await using (var check = host.Services.CreateAsyncScope())
        {
            var db = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var messages = await db.Set<OutboxMessage>()
                .AsNoTracking()
                .Where(x => ids.Contains(x.Id))
                .ToListAsync();
            Assert.Equal(4, messages.Count);
            Assert.All(
                messages,
                message =>
                {
                    Assert.StartsWith(ErasedRecipient.Prefix, message.Recipient);
                    Assert.Null(message.RecipientName);
                    Assert.Null(message.Subject);
                    Assert.Empty(message.Content);
                    Assert.Null(message.LastError);
                }
            );
            Assert.Contains(messages, x => x.Status == OutboxMessageStatus.Unknown);
            Assert.Contains(messages, x => x.Status == OutboxMessageStatus.Cancelled);
            Assert.Contains(messages, x => x.Status == OutboxMessageStatus.Processing);
            Assert.Contains(
                messages,
                x => x.Status == OutboxMessageStatus.Delivered && x.ExternalMessageId == "delivered-evidence"
            );
            Assert.Equal(
                "+351912000081",
                (await db.Set<OutboxMessage>().SingleAsync(x => x.Id == otherId)).Recipient
            );
        }

        var logs = await client.GetFromJsonAsync<CommunicationLogDto[]>("/api/communications/logs");
        var erasedLogs = logs!.Where(x => ids.Contains(x.Id)).ToList();
        Assert.NotEmpty(erasedLogs);
        Assert.All(
            erasedLogs,
            log =>
            {
                Assert.Equal(ErasedRecipient.DisplayName, log.RecipientName);
                Assert.Empty(log.RecipientContact);
            }
        );

        // A worker that read the old contact must not restore it when its HTTP call finishes.
        inFlight.RedirectTo("+351912000082");
        inFlight.MarkAccepted("accepted-after-erasure", DateTimeOffset.UtcNow);
        inFlight.Note("contacto antigo 912000081");
        await OutboxProcessor.PersistAsync(staleDb, inFlight, OutboxMessageStatus.Processing, default);
        staleDb.ChangeTracker.Clear();
        var after = await staleDb.Set<OutboxMessage>().SingleAsync(x => x.Id == processingId);
        Assert.StartsWith(ErasedRecipient.Prefix, after.Recipient);
        Assert.Null(after.LastError);
        Assert.Equal("accepted-after-erasure", after.ExternalMessageId);
        Assert.Equal(OutboxMessageStatus.Accepted, after.Status);

        // A planner holding an earlier snapshot cannot introduce a new identifying copy after erasure.
        var late = OutboxMessage.Create(
            fixture.ClinicId,
            organization,
            "sms",
            "+351912000081",
            name,
            null,
            "Parabéns " + name,
            Guid.NewGuid().ToString(),
            birthdayPatientId: patient
        );
        staleDb.Add(late);
        await staleDb.SaveChangesAsync();
        Assert.StartsWith(ErasedRecipient.Prefix, late.Recipient);
        Assert.Empty(late.Content);
        Assert.Equal(OutboxMessageStatus.Cancelled, late.Status);

        // Upgrade compatibility: an already erased patient can have copies left by the previous version.
        await Sql(
            $"UPDATE communications.outbox_messages SET \"Recipient\" = '+351912000081', \"Content\" = 'Copia antiga' WHERE \"Id\" = '{late.Id}'"
        );
        using var repeated = await Send(
            client,
            HttpMethod.Post,
            $"/api/patients/{patient}/anonymize",
            new { confirmName = "já anonimizado", version = 1 }
        );
        Assert.Equal(HttpStatusCode.NoContent, repeated.StatusCode);
        staleDb.ChangeTracker.Clear();
        var cleaned = await staleDb.Set<OutboxMessage>().SingleAsync(x => x.Id == late.Id);
        Assert.StartsWith(ErasedRecipient.Prefix, cleaned.Recipient);
        Assert.Empty(cleaned.Content);
    }

    [PostgresFact]
    public async Task Missing_email_fingerprint_key_rolls_back_patient_preferences_and_message_erasure()
    {
        await using var host = fixture.Factory.WithWebHostBuilder(b =>
            b.UseSetting("Communications:RecipientHashKey", "")
        );
        using var client = host.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") }
        );
        await Seed(client);
        const string name = "Pessoa fictícia falha atómica";
        var patient = await Created(await Send(client, HttpMethod.Post, "/api/patients", new { name }));
        Guid messageId;
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var organization = await db
                .ClinicOrganizations.Where(x => x.ClinicId == fixture.ClinicId)
                .Select(x => x.OrganizationId)
                .SingleAsync();
            var message = OutboxMessage.Create(
                fixture.ClinicId,
                organization,
                "email",
                "rollback@example.invalid",
                name,
                "Assunto fictício",
                "Conteúdo fictício",
                Guid.NewGuid().ToString(),
                birthdayPatientId: patient
            );
            db.Add(message);
            await db.SaveChangesAsync();
            messageId = message.Id;
        }

        using var erased = await Send(
            client,
            HttpMethod.Post,
            $"/api/patients/{patient}/anonymize",
            new { confirmName = name, version = 1 }
        );
        Assert.Equal(HttpStatusCode.BadRequest, erased.StatusCode);
        await using var check = host.Services.CreateAsyncScope();
        var stored = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var record = await stored.Patients.SingleAsync(x => x.Id == patient);
        Assert.False(record.IsAnonymized);
        Assert.True(record.Active);
        Assert.Equal(name, record.Name);
        Assert.False(await stored.Set<CommunicationPreferences>().AnyAsync(x => x.PatientId == patient));
        Assert.Equal(
            "rollback@example.invalid",
            (await stored.Set<OutboxMessage>().SingleAsync(x => x.Id == messageId)).Recipient
        );
    }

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
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var appointment = await db.Appointments.SingleAsync(x => x.Id == appointmentId);
            Assert.True(appointment.RequestRescheduleByClient("Outro dia", appointment.StartsAt.AddDays(-1)));
            await db.SaveChangesAsync();
        }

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
            "Cliente anonimizado",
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
        var erasedAppointment = await stored
            .Appointments.AsNoTracking()
            .SingleAsync(x => x.Id == appointmentId);
        Assert.Null(erasedAppointment.RescheduleRequestNote);
        Assert.Null(erasedAppointment.RescheduleRequestedAtUtc);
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
        var plan = await client.GetFromJsonAsync<JsonElement>("/api/integrations/xd/sync/preview");
        using var sync = await Send(
            client,
            HttpMethod.Post,
            "/api/integrations/xd/sync",
            new { planToken = plan.GetProperty("planToken").GetString() }
        );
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
        Assert.DoesNotContain("'unsafe-inline'", csp);
        Assert.Contains("style-src-attr 'none';", csp);
        Assert.Contains("frame-ancestors 'none'", csp);
        Assert.Contains("frame-src https://www.google.com;", csp);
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
                administrativeNotes = name,
            },
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.Created, booked.StatusCode);
        var appointmentId = (await booked.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("id")
            .GetGuid();
        var appointmentPaymentId = await Created(
            await Send(
                client,
                HttpMethod.Post,
                "/api/cash-register/movements",
                new
                {
                    appointmentId,
                    type = "Income",
                    method = "Card",
                    amount = 30m,
                    description = $"Nota pagamento {name}",
                },
                Guid.NewGuid().ToString("N")
            )
        );
        using var upcoming = await Send(
            client,
            HttpMethod.Post,
            $"/api/patients/{patient}/anonymize",
            new { confirmName = name, version }
        );
        Assert.Equal(HttpStatusCode.Conflict, upcoming.StatusCode);
        await Sql($"UPDATE \"Appointments\" SET \"Status\" = 'Cancelled' WHERE \"PatientId\" = '{patient}'");
        var (manualId, saleId) = await RecordOperationalTextAsync(client, patient, name);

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
            ("Cliente anonimizado", null, null, null, false),
            (stored.Name, stored.Email, stored.Phone, stored.TaxNumber, stored.Active)
        );
        Assert.Equal(1, await db.ClinicalRecords.CountAsync(x => x.PatientId == patient));
        Assert.Null(
            await db
                .Appointments.Where(x => x.PatientId == patient)
                .Select(x => x.AdministrativeNotes)
                .SingleAsync()
        );
        var manual = await db.CashMovements.SingleAsync(x => x.Id == manualId);
        Assert.Equal(
            ("Descrição anonimizada", 5m, patient),
            (manual.Description, manual.Amount, manual.PatientId)
        );
        var appointmentPayment = await db.CashMovements.SingleAsync(x => x.Id == appointmentPaymentId);
        Assert.Equal(
            ("Descrição anonimizada", 30m, appointmentId, CashMovementType.Income),
            (
                appointmentPayment.Description,
                appointmentPayment.Amount,
                appointmentPayment.AppointmentId,
                appointmentPayment.Type
            )
        );
        var sale = await db.Sales.SingleAsync(x => x.Id == saleId);
        Assert.Equal("Motivo anonimizado", sale.VoidReason);
        Assert.Equal(20m, sale.Total);
        Assert.NotNull(sale.VoidedAt);
        Assert.Equal(2, await db.CashMovements.CountAsync(x => x.SaleId == saleId));
        Assert.Equal(1, await Audits("Patient.Anonymized", patient));

        // New movements for an anonymized patient (direct or via an appointment) are rejected.
        using var blockedAppointmentMovement = await Send(
            client,
            HttpMethod.Post,
            "/api/cash-register/movements",
            new
            {
                appointmentId,
                type = "Expense",
                method = "Card",
                amount = 5m,
                description = "Texto novo após anonimização",
            },
            Guid.NewGuid().ToString("N")
        );
        Assert.Equal(HttpStatusCode.Conflict, blockedAppointmentMovement.StatusCode);
        Assert.Contains(
            "Esta ficha foi anonimizada.",
            await blockedAppointmentMovement.Content.ReadAsStringAsync()
        );
        using var blockedManualMovement = await Send(
            client,
            HttpMethod.Post,
            "/api/cash-register/movements",
            new
            {
                patientId = patient,
                type = "Income",
                method = "Card",
                amount = 5m,
                description = "Texto manual após anonimização",
            },
            Guid.NewGuid().ToString("N")
        );
        Assert.Equal(HttpStatusCode.Conflict, blockedManualMovement.StatusCode);
        Assert.Contains(
            "Esta ficha foi anonimizada.",
            await blockedManualMovement.Content.ReadAsStringAsync()
        );
        // Repeating the request is harmless.
        using var again = await Send(
            client,
            HttpMethod.Post,
            $"/api/patients/{patient}/anonymize",
            new { confirmName = "x", version }
        );
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
    }

    private static async Task<(Guid Manual, Guid Sale)> RecordOperationalTextAsync(
        HttpClient client,
        Guid patient,
        string name
    )
    {
        var manual = await Created(
            await Send(
                client,
                HttpMethod.Post,
                "/api/cash-register/movements",
                new
                {
                    patientId = patient,
                    type = "Income",
                    method = "Card",
                    amount = 5m,
                    description = name,
                },
                Guid.NewGuid().ToString("N")
            )
        );
        var article = await Created(
            await Send(
                client,
                HttpMethod.Post,
                "/api/articles",
                new
                {
                    name = $"Privacidade {Guid.NewGuid():N}",
                    price = 20m,
                    taxRate = 23m,
                    kind = "Product",
                }
            )
        );
        var sale = await Created(
            await Send(
                client,
                HttpMethod.Post,
                "/api/sales",
                new
                {
                    patientId = patient,
                    method = "Card",
                    items = new[] { new { articleId = article, quantity = 1 } },
                },
                Guid.NewGuid().ToString("N")
            )
        );
        using var voided = await Send(
            client,
            HttpMethod.Post,
            $"/api/sales/{sale}/void",
            new { reason = name }
        );
        Assert.Equal(HttpStatusCode.OK, voided.StatusCode);
        return (manual, sale);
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

    private async Task<(HttpClient Client, Guid Service, Guid Practitioner)> Seed(HttpClient? client = null)
    {
        client ??= fixture.Client();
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
