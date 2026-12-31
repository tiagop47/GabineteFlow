using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class SessionPackTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public async Task Templates_accept_local_articles_reject_xd_and_duplicates()
    {
        using var client = await Login();
        var article = await Article(client);
        var xdArticle = await XdArticle(client);

        using var xd = await Send(
            client,
            HttpMethod.Post,
            "/api/session-packs/templates",
            new { articleId = xdArticle, sessionCount = 5 }
        );
        Assert.Equal(HttpStatusCode.BadRequest, xd.StatusCode);

        using var created = await Send(
            client,
            HttpMethod.Post,
            "/api/session-packs/templates",
            new
            {
                articleId = article,
                sessionCount = 5,
                validityDays = 90,
            }
        );
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var template = await created.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(5, template.GetProperty("sessionCount").GetInt32());
        Assert.Equal(article, template.GetProperty("articleId").GetGuid());

        using var duplicate = await Send(
            client,
            HttpMethod.Post,
            "/api/session-packs/templates",
            new { articleId = article, sessionCount = 3 }
        );
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        var listed = await client.GetFromJsonAsync<JsonElement[]>("/api/session-packs/templates");
        Assert.Contains(listed!, x => x.GetProperty("id").GetGuid() == template.GetProperty("id").GetGuid());

        using var stale = await Send(
            client,
            HttpMethod.Put,
            $"/api/session-packs/templates/{template.GetProperty("id").GetGuid()}",
            new
            {
                serviceId = (Guid?)null,
                sessionCount = 8,
                validityDays = (int?)null,
                active = true,
                version = 99,
            }
        );
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        using var updated = await Send(
            client,
            HttpMethod.Put,
            $"/api/session-packs/templates/{template.GetProperty("id").GetGuid()}",
            new
            {
                serviceId = (Guid?)null,
                sessionCount = 8,
                validityDays = (int?)null,
                active = false,
                version = 1,
            }
        );
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.False(
            (await updated.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("active").GetBoolean()
        );
    }

    [PostgresFact]
    public async Task Selling_a_pack_requires_an_active_patient_and_grants_sessions()
    {
        using var client = await Login();
        var packArticle = await Article(client);
        await Template(client, packArticle, 4);
        var patient = await Patient(client);

        using var noPatient = await Sell(client, packArticle, null);
        Assert.Equal(HttpStatusCode.BadRequest, noPatient.StatusCode);

        using var sold = await Sell(client, packArticle, patient, 2);
        Assert.Equal(HttpStatusCode.Created, sold.StatusCode);

        var packs = await client.GetFromJsonAsync<JsonElement[]>($"/api/session-packs/patients/{patient}");
        var pack = Assert.Single(packs!);
        Assert.Equal(8, pack.GetProperty("grantedSessions").GetInt32());
        Assert.Equal(8, pack.GetProperty("remainingSessions").GetInt32());
        Assert.Equal("Active", pack.GetProperty("status").GetString());
        var purchase = Assert.Single(
            pack.GetProperty("entries").EnumerateArray(),
            e => e.GetProperty("kind").GetString() == "Purchase"
        );
        Assert.Equal(8, purchase.GetProperty("delta").GetInt32());
        Assert.Equal(8, purchase.GetProperty("balanceAfter").GetInt32());
    }

    [PostgresFact]
    public async Task Selling_a_pack_to_an_archived_patient_is_refused()
    {
        using var client = await Login();
        var packArticle = await Article(client);
        await Template(client, packArticle);
        var patient = await Patient(client);
        var view = await client.GetFromJsonAsync<JsonElement>($"/api/patients/{patient}");
        using var archived = await Send(
            client,
            HttpMethod.Put,
            $"/api/patients/{patient}/active",
            new { active = false, version = view.GetProperty("version").GetInt32() }
        );
        Assert.Equal(HttpStatusCode.OK, archived.StatusCode);

        using var sold = await Sell(client, packArticle, patient);
        Assert.Equal(HttpStatusCode.Conflict, sold.StatusCode);
    }

    [PostgresFact]
    public async Task Settle_pack_consumes_fefo_once_and_shares_the_payment_claim()
    {
        using var client = await Login();
        var (patient, service, practitioner) = await Seed(client);
        var lateArticle = await Article(client);
        var earlyArticle = await Article(client);
        await Template(client, lateArticle, 2, 60);
        await Template(client, earlyArticle, 2, 10);
        using var sold = await Sell(client, [lateArticle, earlyArticle], patient);
        Assert.Equal(HttpStatusCode.Created, sold.StatusCode);

        var packs = await client.GetFromJsonAsync<JsonElement[]>($"/api/session-packs/patients/{patient}");
        Assert.Equal(2, packs!.Length);
        var early = packs
            .OrderBy(x => x.GetProperty("expiresAtUtc").GetDateTimeOffset())
            .First()
            .GetProperty("id")
            .GetGuid();

        var first = await Appointment(client, patient, service, practitioner);
        var second = await Appointment(client, patient, service, practitioner);
        var firstKey = Key();

        using var settled = await SettlePack(client, first, firstKey);
        Assert.Equal(HttpStatusCode.OK, settled.StatusCode);
        var result = await settled.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(first, result.GetProperty("appointmentId").GetGuid());
        Assert.Equal(early, result.GetProperty("packId").GetGuid());
        Assert.Equal(1, result.GetProperty("remainingSessions").GetInt32());
        Assert.Equal(1, result.GetProperty("consumedSessions").GetInt32());

        // Same key replays the stored result; a different key on the same appointment conflicts.
        using var replay = await SettlePack(client, first, firstKey);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(
            result.GetProperty("packId").GetGuid(),
            (await replay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("packId").GetGuid()
        );
        using var otherKey = await SettlePack(client, first, Key());
        Assert.Equal(HttpStatusCode.Conflict, otherKey.StatusCode);

        // A cash movement on the same appointment loses the shared PaymentRecorded claim.
        using var cash = await CashSettle(client, second);
        Assert.Equal(HttpStatusCode.Created, cash.StatusCode);
        using var blocked = await SettlePack(client, second, Key());
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);

        // The second appointment still consumes from the FEFO pack, now down to one session.
        var third = await Appointment(client, patient, service, practitioner);
        using var settledThird = await SettlePack(client, third, Key());
        Assert.Equal(HttpStatusCode.OK, settledThird.StatusCode);
        Assert.Equal(
            early,
            (await settledThird.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("packId").GetGuid()
        );
        using var historical = await SettlePack(client, first, firstKey);
        Assert.Equal(HttpStatusCode.OK, historical.StatusCode);
        var replayed = await historical.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, replayed.GetProperty("remainingSessions").GetInt32());
        Assert.Equal(1, replayed.GetProperty("consumedSessions").GetInt32());
        Assert.Equal(2, replayed.GetProperty("grantedSessions").GetInt32());

        var late = packs.Single(x => x.GetProperty("id").GetGuid() != early).GetProperty("id").GetGuid();
        using var changedPack = await SettlePack(client, first, firstKey, late);
        Assert.Equal(HttpStatusCode.Conflict, changedPack.StatusCode);
        using var changedChoice = await SettlePack(client, first, firstKey, early);
        Assert.Equal(HttpStatusCode.Conflict, changedChoice.StatusCode);

        var after = await client.GetFromJsonAsync<JsonElement[]>($"/api/session-packs/patients/{patient}");
        var consumed = after!
            .Single(x => x.GetProperty("id").GetGuid() == early)
            .GetProperty("entries")
            .EnumerateArray()
            .Where(x => x.GetProperty("kind").GetString() == "Consume")
            .ToList();
        Assert.Equal(2, consumed.Count);
    }

    [PostgresFact]
    public async Task Concurrent_and_repeated_cancellations_restore_a_pack_session_once()
    {
        using var client = await Login();
        using var secondClient = await Login("reception");
        var (patient, service, practitioner) = await Seed(client);
        var article = await Article(client);
        await Template(client, article, 4);
        using var sold = await Sell(client, article, patient);
        Assert.Equal(HttpStatusCode.Created, sold.StatusCode);
        var appointment = await Appointment(client, patient, service, practitioner);
        using var settled = await SettlePack(client, appointment, Key());
        Assert.Equal(HttpStatusCode.OK, settled.StatusCode);
        var version = await AppointmentVersion(client, appointment);
        var route = $"/api/appointments/{appointment}/cancel";

        var responses = await Task.WhenAll(
            Send(client, HttpMethod.Post, route, new { }, ifMatch: version),
            Send(secondClient, HttpMethod.Post, route, new { }, ifMatch: version)
        );
        var winner = Assert.Single(responses, x => x.StatusCode == HttpStatusCode.OK);
        Assert.Single(responses, x => x.StatusCode == HttpStatusCode.PreconditionFailed);
        var cancelledBody = await winner.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(cancelledBody.GetProperty("paymentRecorded").GetBoolean());
        foreach (var response in responses)
        {
            response.Dispose();
        }

        using var repeated = await Send(client, HttpMethod.Post, route, new { }, ifMatch: version + 1);
        Assert.Equal(HttpStatusCode.BadRequest, repeated.StatusCode);

        var detail = await client.GetFromJsonAsync<JsonElement>($"/api/appointments/{appointment}");
        Assert.False(detail.GetProperty("appointment").GetProperty("paymentRecorded").GetBoolean());

        var pack = Assert.Single(
            (await client.GetFromJsonAsync<JsonElement[]>($"/api/session-packs/patients/{patient}"))!
        );
        Assert.Equal(4, pack.GetProperty("remainingSessions").GetInt32());
        Assert.Equal(0, pack.GetProperty("consumedSessions").GetInt32());
        var restored = Assert.Single(
            pack.GetProperty("entries").EnumerateArray(),
            x => x.GetProperty("kind").GetString() == "Restore"
        );
        Assert.Equal(appointment, restored.GetProperty("appointmentId").GetGuid());
        Assert.Equal(1, restored.GetProperty("delta").GetInt32());
        Assert.Equal(4, restored.GetProperty("balanceAfter").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(restored.GetProperty("reason").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(restored.GetProperty("actorId").GetString()));
    }

    [PostgresFact]
    public async Task Cancelling_a_past_appointment_of_an_anonymized_patient_does_not_restore_pack_session()
    {
        using var client = await Login();
        var (patient, service, practitioner) = await Seed(client);
        var article = await Article(client);
        await Template(client, article, 1);
        using var sold = await Sell(client, article, patient);
        Assert.Equal(HttpStatusCode.Created, sold.StatusCode);

        // Book a past appointment so anonymization is allowed once the 1-session pack is exhausted.
        var pastStart = DateTimeOffset.UtcNow.AddHours(-3);
        using var created = await Send(
            client,
            HttpMethod.Post,
            "/api/appointments",
            new
            {
                patientId = patient,
                serviceId = service,
                practitionerId = practitioner,
                startsAt = pastStart,
            },
            Key()
        );
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var appointment = (await created.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("id")
            .GetGuid();

        using var settled = await SettlePack(client, appointment, Key());
        Assert.Equal(HttpStatusCode.OK, settled.StatusCode);

        var view = await client.GetFromJsonAsync<JsonElement>($"/api/patients/{patient}");
        using var anonymized = await Send(
            client,
            HttpMethod.Post,
            $"/api/patients/{patient}/anonymize",
            new
            {
                confirmName = view.GetProperty("name").GetString(),
                version = view.GetProperty("version").GetInt32(),
            }
        );
        Assert.Equal(HttpStatusCode.NoContent, anonymized.StatusCode);

        var version = await AppointmentVersion(client, appointment);
        using var cancelled = await Send(
            client,
            HttpMethod.Post,
            $"/api/appointments/{appointment}/cancel",
            new { },
            ifMatch: version
        );
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        var cancelledBody = await cancelled.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Cancelled", cancelledBody.GetProperty("status").GetString());
        Assert.True(cancelledBody.GetProperty("paymentRecorded").GetBoolean());

        var pack = Assert.Single(
            (await client.GetFromJsonAsync<JsonElement[]>($"/api/session-packs/patients/{patient}"))!
        );
        Assert.Equal(0, pack.GetProperty("remainingSessions").GetInt32());
        Assert.Equal(1, pack.GetProperty("consumedSessions").GetInt32());
        Assert.DoesNotContain(
            pack.GetProperty("entries").EnumerateArray(),
            x => x.GetProperty("kind").GetString() == "Restore"
        );
    }

    [PostgresFact]
    public async Task Settle_pack_requires_idempotency_key_and_rejects_practitioners()
    {
        using var client = await Login();
        var (patient, service, practitioner) = await Seed(client);
        var packArticle = await Article(client);
        await Template(client, packArticle);
        using var sold = await Sell(client, packArticle, patient);
        Assert.Equal(HttpStatusCode.Created, sold.StatusCode);
        var appointment = await Appointment(client, patient, service, practitioner);

        using var noKey = await Send(
            client,
            HttpMethod.Post,
            $"/api/appointments/{appointment}/settle-pack",
            new { packId = (Guid?)null }
        );
        Assert.Equal(HttpStatusCode.BadRequest, noKey.StatusCode);

        var (username, _) = await CreatePractitioner("Profissional login");
        using var employee = await Login(username);
        using var denied = await SettlePack(employee, appointment, Key());
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    [PostgresFact]
    public async Task Concurrent_settle_pack_requests_share_one_claim()
    {
        using var client = await Login();
        var (patient, service, practitioner) = await Seed(client);
        var packArticle = await Article(client);
        await Template(client, packArticle, 5);
        using var sold = await Sell(client, packArticle, patient);
        Assert.Equal(HttpStatusCode.Created, sold.StatusCode);
        var appointment = await Appointment(client, patient, service, practitioner);

        // The same Idempotency-Key raced on one appointment: every caller replays the single settlement.
        var sharedKey = Key();
        var sameKey = await Task.WhenAll(
            Enumerable.Range(0, 4).Select(_ => SettlePack(client, appointment, sharedKey))
        );
        try
        {
            Assert.All(sameKey, x => Assert.Equal(HttpStatusCode.OK, x.StatusCode));
        }
        finally
        {
            foreach (var response in sameKey)
            {
                response.Dispose();
            }
        }

        // Distinct keys raced on another appointment: exactly one settlement wins, the rest conflict.
        var other = await Appointment(client, patient, service, practitioner);
        var keys = Enumerable.Range(0, 4).Select(_ => Key()).ToArray();
        var raced = await Task.WhenAll(keys.Select(key => SettlePack(client, other, key)));
        try
        {
            Assert.Equal(1, raced.Count(x => x.StatusCode == HttpStatusCode.OK));
            Assert.Equal(keys.Length - 1, raced.Count(x => x.StatusCode == HttpStatusCode.Conflict));
        }
        finally
        {
            foreach (var response in raced)
            {
                response.Dispose();
            }
        }

        var packs = await client.GetFromJsonAsync<JsonElement[]>($"/api/session-packs/patients/{patient}");
        var pack = Assert.Single(packs!);
        Assert.Equal(3, pack.GetProperty("remainingSessions").GetInt32());
        Assert.Equal(2, pack.GetProperty("consumedSessions").GetInt32());
        Assert.Equal(
            2,
            pack.GetProperty("entries")
                .EnumerateArray()
                .Count(x => x.GetProperty("kind").GetString() == "Consume")
        );
    }

    [PostgresFact]
    public async Task Settle_free_and_pack_share_the_same_claim()
    {
        using var client = await Login();
        var patient = await Patient(client);
        var service = await Service(client, 0m);
        var practitioner = await Practitioner("Profissional free");

        var appointment = await Appointment(client, patient, service, practitioner);
        var version = await AppointmentVersion(client, appointment);
        using var free = await Send(
            client,
            HttpMethod.Post,
            $"/api/appointments/{appointment}/settle-free",
            new { },
            ifMatch: version
        );
        Assert.Equal(HttpStatusCode.OK, free.StatusCode);

        var packArticle = await Article(client);
        await Template(client, packArticle);
        using var sold = await Sell(client, packArticle, patient);
        Assert.Equal(HttpStatusCode.Created, sold.StatusCode);
        using var blocked = await SettlePack(client, appointment, Key());
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
    }

    [PostgresFact]
    public async Task Voiding_a_sale_with_consumed_sessions_conflicts_but_voids_clean_packs()
    {
        using var client = await Login();
        var (patient, service, practitioner) = await Seed(client);
        var packArticle = await Article(client);
        await Template(client, packArticle, 3);

        var cleanSale = await SaleId(client, packArticle, patient);
        using (var voided = await Void(client, cleanSale))
        {
            Assert.Equal(HttpStatusCode.OK, voided.StatusCode);
        }

        var packs = await client.GetFromJsonAsync<JsonElement[]>($"/api/session-packs/patients/{patient}");
        var voidedPack = Assert.Single(packs!, x => x.GetProperty("saleId").GetGuid() == cleanSale);
        Assert.Equal("Voided", voidedPack.GetProperty("status").GetString());
        Assert.Equal(0, voidedPack.GetProperty("remainingSessions").GetInt32());
        Assert.Contains(
            voidedPack.GetProperty("entries").EnumerateArray(),
            e => e.GetProperty("kind").GetString() == "Void"
        );

        var usedSale = await SaleId(client, packArticle, patient);
        var appointment = await Appointment(client, patient, service, practitioner);
        using (var settled = await SettlePack(client, appointment, Key()))
        {
            Assert.Equal(HttpStatusCode.OK, settled.StatusCode);
        }

        using var blocked = await Void(client, usedSale);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
    }

    [PostgresFact]
    public async Task Adjust_is_admin_only_validates_balance_and_version()
    {
        using var admin = await Login();
        var packArticle = await Article(admin);
        await Template(admin, packArticle, 2);
        var patient = await Patient(admin);
        using var sold = await Sell(admin, packArticle, patient);
        Assert.Equal(HttpStatusCode.Created, sold.StatusCode);
        var packId = (await admin.GetFromJsonAsync<JsonElement[]>($"/api/session-packs/patients/{patient}"))!
            .Single()
            .GetProperty("id")
            .GetGuid();

        using var reception = await Login("reception");
        using var denied = await Send(
            reception,
            HttpMethod.Post,
            $"/api/session-packs/{packId}/adjust",
            new
            {
                delta = 1,
                reason = "Ajuste",
                version = 1,
            }
        );
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        using var negative = await Send(
            admin,
            HttpMethod.Post,
            $"/api/session-packs/{packId}/adjust",
            new
            {
                delta = -5,
                reason = "Saldo negativo",
                version = 1,
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, negative.StatusCode);

        using var zero = await Send(
            admin,
            HttpMethod.Post,
            $"/api/session-packs/{packId}/adjust",
            new
            {
                delta = 0,
                reason = "Sem efeito",
                version = 1,
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, zero.StatusCode);

        using var stale = await Send(
            admin,
            HttpMethod.Post,
            $"/api/session-packs/{packId}/adjust",
            new
            {
                delta = 1,
                reason = "Correção",
                version = 99,
            }
        );
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);

        using var adjusted = await Send(
            admin,
            HttpMethod.Post,
            $"/api/session-packs/{packId}/adjust",
            new
            {
                delta = 3,
                reason = "Bónus de campanhas",
                version = 1,
            }
        );
        Assert.Equal(HttpStatusCode.OK, adjusted.StatusCode);
        var view = await adjusted.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(5, view.GetProperty("grantedSessions").GetInt32());
        Assert.Equal(5, view.GetProperty("remainingSessions").GetInt32());
        Assert.Contains(
            view.GetProperty("entries").EnumerateArray(),
            e =>
                e.GetProperty("kind").GetString() == "Adjust"
                && e.GetProperty("delta").GetInt32() == 3
                && e.GetProperty("reason").GetString() == "Bónus de campanhas"
        );
    }

    [PostgresFact]
    public async Task Anonymize_is_blocked_while_a_pack_has_balance()
    {
        using var client = await Login();
        var patient = await Patient(client);
        var packArticle = await Article(client);
        await Template(client, packArticle);
        using var sold = await Sell(client, packArticle, patient);
        Assert.Equal(HttpStatusCode.Created, sold.StatusCode);

        var view = await client.GetFromJsonAsync<JsonElement>($"/api/patients/{patient}");
        using var denied = await Send(
            client,
            HttpMethod.Post,
            $"/api/patients/{patient}/anonymize",
            new
            {
                confirmName = view.GetProperty("name").GetString(),
                version = view.GetProperty("version").GetInt32(),
            }
        );
        Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
    }

    // The GDPR export includes the packs and their ledger movements.
    [PostgresFact]
    public async Task Patient_export_includes_session_packs()
    {
        using var client = await Login();
        var patient = await Patient(client);
        var packArticle = await Article(client);
        await Template(client, packArticle, 6);
        using var sold = await Sell(client, packArticle, patient);
        Assert.Equal(HttpStatusCode.Created, sold.StatusCode);

        var export = await client.GetFromJsonAsync<JsonElement>($"/api/patients/{patient}/export");
        var pack = Assert.Single(export!.GetProperty("sessionPacks").EnumerateArray());
        Assert.Equal(6, pack.GetProperty("grantedSessions").GetInt32());
        Assert.Single(
            pack.GetProperty("entries").EnumerateArray(),
            e => e.GetProperty("kind").GetString() == "Purchase"
        );
    }

    private async Task<HttpClient> Login(string user = "admin")
    {
        var client = fixture.Client();
        using var login = await Send(
            client,
            HttpMethod.Post,
            "/api/auth/login",
            new { username = user, password = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        return client;
    }

    private static string Key()
    {
        return Guid.NewGuid().ToString("N");
    }

    private async Task<(Guid Patient, Guid Service, Guid Practitioner)> Seed(HttpClient client)
    {
        var patient = await Patient(client);
        var service = await Service(client, 35m);
        var (_, practitioner) = await CreatePractitioner("Profissional " + Guid.NewGuid().ToString("N")[..6]);
        return (patient, service, practitioner);
    }

    private static async Task<Guid> Patient(HttpClient client)
    {
        var created = await Created(
            client,
            "/api/patients",
            new { name = "Paciente " + Guid.NewGuid().ToString("N")[..8] }
        );
        return created.GetProperty("id").GetGuid();
    }

    private static async Task<Guid> Service(HttpClient client, decimal price)
    {
        var created = await Created(
            client,
            "/api/services",
            new
            {
                name = "Serviço " + Guid.NewGuid().ToString("N")[..8],
                durationMinutes = 30,
                price,
            }
        );
        return created.GetProperty("id").GetGuid();
    }

    private async Task<Guid> Practitioner(string name)
    {
        return (await CreatePractitioner(name)).Practitioner;
    }

    private async Task<(string Username, Guid Practitioner)> CreatePractitioner(string name)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var organization = await db
            .ClinicOrganizations.Where(x => x.ClinicId == fixture.ClinicId)
            .Select(x => x.OrganizationId)
            .SingleAsync();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var username = "fixture-" + Guid.NewGuid().ToString("N");
        var user = new AppUser { UserName = username, ClinicId = fixture.ClinicId };
        Assert.True((await users.CreateAsync(user, fixture.Password)).Succeeded);
        Assert.True((await users.AddToRoleAsync(user, "Practitioner")).Succeeded);
        var staff = new StaffMember(organization, user.Id, name);
        var practitioner = new Practitioner(fixture.ClinicId, name);
        db.StaffMembers.Add(staff);
        db.Practitioners.Add(practitioner);
        db.PractitionerStaffLinks.Add(
            new PractitionerStaffLink(fixture.ClinicId, practitioner.Id, organization, staff.Id)
        );
        await db.SaveChangesAsync();
        return (username, practitioner.Id);
    }

    private static async Task<Guid> Article(HttpClient client)
    {
        var created = await Created(
            client,
            "/api/articles",
            new
            {
                name = "Pack " + Guid.NewGuid().ToString("N")[..8],
                price = 50m,
                taxRate = 23m,
                kind = "Product",
            }
        );
        return created.GetProperty("id").GetGuid();
    }

    private async Task<Guid> XdArticle(HttpClient client)
    {
        fixture.Xd.ArticleCatalog = new XdArticleCatalog(
            fixture.Xd.ConnectionId,
            [],
            [new XdCatalogArticle("XD-PACK", "Pack XD", 50m, 23m, ArticleKind.Product, null, false)],
            new HashSet<string> { "XD-PACK" },
            0
        );
        using var imported = await Send(client, HttpMethod.Post, "/api/articles/import-xd", new { });
        Assert.Equal(HttpStatusCode.OK, imported.StatusCode);
        var articles = await client.GetFromJsonAsync<JsonElement[]>("/api/articles");
        return articles!
            .Single(x =>
                x.GetProperty("fromXd").GetBoolean() && x.GetProperty("code").GetString() == "XD-PACK"
            )
            .GetProperty("id")
            .GetGuid();
    }

    private static async Task Template(
        HttpClient client,
        Guid article,
        int sessionCount = 5,
        int? validityDays = null,
        Guid? serviceId = null
    )
    {
        using var created = await Send(
            client,
            HttpMethod.Post,
            "/api/session-packs/templates",
            new
            {
                articleId = article,
                serviceId,
                sessionCount,
                validityDays,
            }
        );
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
    }

    private static async Task<Guid> SaleId(HttpClient client, Guid article, Guid patient)
    {
        using var sold = await Sell(client, [article], patient);
        Assert.Equal(HttpStatusCode.Created, sold.StatusCode);
        return (await sold.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static Task<HttpResponseMessage> Sell(
        HttpClient client,
        Guid article,
        Guid? patientId,
        int quantity = 1
    )
    {
        return Sell(client, [article], patientId, [quantity]);
    }

    private static Task<HttpResponseMessage> Sell(
        HttpClient client,
        Guid[] articles,
        Guid? patientId,
        int[]? quantities = null
    )
    {
        return Send(
            client,
            HttpMethod.Post,
            "/api/sales",
            new
            {
                method = "Cash",
                patientId,
                items = articles
                    .Select((id, i) => new { articleId = id, quantity = quantities?[i] ?? 1 })
                    .ToArray(),
            },
            Key()
        );
    }

    private static Task<HttpResponseMessage> Void(HttpClient client, Guid sale)
    {
        return Send(client, HttpMethod.Post, $"/api/sales/{sale}/void", new { reason = "Anulação de teste" });
    }

    private static int nextAppointmentOffset;

    private static async Task<Guid> Appointment(
        HttpClient client,
        Guid patient,
        Guid service,
        Guid practitioner
    )
    {
        var offset = Interlocked.Increment(ref nextAppointmentOffset);
        using var created = await Send(
            client,
            HttpMethod.Post,
            "/api/appointments",
            new
            {
                patientId = patient,
                serviceId = service,
                practitionerId = practitioner,
                startsAt = DateTimeOffset.UtcNow.AddDays(3).AddHours(offset * 2).ToString("O"),
            },
            Key()
        );
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        return (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static Task<HttpResponseMessage> SettlePack(
        HttpClient client,
        Guid appointment,
        string key,
        Guid? packId = null
    )
    {
        return Send(
            client,
            HttpMethod.Post,
            $"/api/appointments/{appointment}/settle-pack",
            new { packId },
            key
        );
    }

    private static async Task<int> AppointmentVersion(HttpClient client, Guid appointment)
    {
        return (await client.GetFromJsonAsync<JsonElement>($"/api/appointments/{appointment}"))
            .GetProperty("appointment")
            .GetProperty("version")
            .GetInt32();
    }

    private static Task<HttpResponseMessage> CashSettle(HttpClient client, Guid appointment)
    {
        return Send(
            client,
            HttpMethod.Post,
            "/api/cash-register/movements",
            new
            {
                appointmentId = appointment,
                type = "Income",
                method = "Cash",
                amount = 35m,
                description = "Liquidação da consulta",
            }
        );
    }

    private static async Task<JsonElement> Created(HttpClient client, string url, object body)
    {
        using var response = await Send(client, HttpMethod.Post, url, body);
        Assert.True(
            response.StatusCode == HttpStatusCode.Created,
            await response.Content.ReadAsStringAsync()
        );
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<HttpResponseMessage> Send(
        HttpClient client,
        HttpMethod method,
        string url,
        object body,
        string? key = null,
        int? ifMatch = null
    )
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        if (key is not null)
        {
            request.Headers.Add("Idempotency-Key", key);
        }

        if (ifMatch.HasValue)
        {
            request.Headers.Add("If-Match", $"\"{ifMatch.Value}\"");
        }

        return await client.SendAsync(request);
    }
}
