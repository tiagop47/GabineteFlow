using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Infrastructure;
using GabineteFlow.Scheduling.Availability;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class PatientPortalPacksTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string HashKey = "test-only-portal-hmac-key-at-least-32-chars";

    private sealed record BookingSetup(
        HttpClient Staff,
        string Slug,
        Guid Service,
        Guid Practitioner,
        DateOnly Day,
        DateTimeOffset[] Slots
    );

    [PostgresFact]
    public async Task Portal_packs_show_only_the_owners_usable_packs_of_this_clinic()
    {
        var s = await ConfigureBookingAsync();
        using var staff = s.Staff;
        var email = $"packs-{Guid.NewGuid():N}@example.invalid";
        using var visitor = await AuthenticatePortalVisitorAsync(Anonymous(), s.Slug, email);
        var ownerId = await PortalOwnerIdAsync(email);
        var patientId = await BindOwnerToPatientAsync(s, ownerId, email);

        // Visible packs of the bound patient: soon-expiring, later-expiring and without expiry.
        var soonArticle = await Article(staff, "Pack Portal Cedo");
        await Template(staff, soonArticle, 4, 1, s.Service);
        Assert.Equal(HttpStatusCode.Created, (await Sell(staff, soonArticle, patientId)).StatusCode);

        var laterArticle = await Article(staff, "Pack Portal Tarde");
        await Template(staff, laterArticle, 3, 30);
        Assert.Equal(HttpStatusCode.Created, (await Sell(staff, laterArticle, patientId)).StatusCode);

        var openArticle = await Article(staff, "Pack Portal Sem Validade");
        await Template(staff, openArticle, 2);
        Assert.Equal(HttpStatusCode.Created, (await Sell(staff, openArticle, patientId)).StatusCode);

        // Excluded: consumed, expired, voided, another patient's and another clinic's packs.
        var consumedArticle = await Article(staff, "Pack Portal Consumido");
        await Template(staff, consumedArticle, 1);
        Assert.Equal(HttpStatusCode.Created, (await Sell(staff, consumedArticle, patientId)).StatusCode);
        await AdjustToZeroAsync(staff, patientId, "Pack Portal Consumido");

        var expiredArticle = await Article(staff, "Pack Portal Expirado");
        await Template(staff, expiredArticle, 5, 1);
        Assert.Equal(HttpStatusCode.Created, (await Sell(staff, expiredArticle, patientId)).StatusCode);
        await ExpirePackAsync(staff, patientId, "Pack Portal Expirado");

        var voidedArticle = await Article(staff, "Pack Portal Anulado");
        await Template(staff, voidedArticle, 5);
        var voidedSale = await Sell(staff, voidedArticle, patientId);
        Assert.Equal(HttpStatusCode.Created, voidedSale.StatusCode);
        var voidedSaleId = (await voidedSale.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("id")
            .GetGuid();
        using (var voided = await Void(staff, voidedSaleId))
        {
            Assert.Equal(HttpStatusCode.OK, voided.StatusCode);
        }

        var otherPatient = await NewPatient(staff, "Outra Pessoa Portal");
        var foreignArticle = await Article(staff, "Pack Portal Alheio");
        await Template(staff, foreignArticle, 6);
        Assert.Equal(HttpStatusCode.Created, (await Sell(staff, foreignArticle, otherPatient)).StatusCode);

        await AddClinicBPackAsync(patientId);

        using var response = await visitor.GetAsync($"/api/public/patient-portal/{s.Slug}/packs");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var items = (await response.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();
        Assert.Equal(3, items.Count);
        Assert.Equal(
            [
                "expiresAt",
                "expiringSoon",
                "id",
                "packName",
                "remainingSessions",
                "serviceId",
                "serviceName",
                "totalSessions",
            ],
            items[0].EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray()
        );

        var soon = items[0];
        Assert.Equal("Pack Portal Cedo", soon.GetProperty("packName").GetString());
        Assert.Equal(4, soon.GetProperty("totalSessions").GetInt32());
        Assert.Equal(4, soon.GetProperty("remainingSessions").GetInt32());
        Assert.Equal(s.Service, soon.GetProperty("serviceId").GetGuid());
        Assert.Equal(await ServiceNameAsync(s.Service), soon.GetProperty("serviceName").GetString());
        Assert.True(soon.GetProperty("expiringSoon").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, soon.GetProperty("expiresAt").ValueKind);

        var later = items[1];
        Assert.Equal("Pack Portal Tarde", later.GetProperty("packName").GetString());
        Assert.False(later.GetProperty("expiringSoon").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, later.GetProperty("expiresAt").ValueKind);

        var open = items[2];
        Assert.Equal("Pack Portal Sem Validade", open.GetProperty("packName").GetString());
        Assert.False(open.GetProperty("expiringSoon").GetBoolean());
        Assert.Equal(JsonValueKind.Null, open.GetProperty("expiresAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, open.GetProperty("serviceId").ValueKind);
        Assert.Equal(JsonValueKind.Null, open.GetProperty("serviceName").ValueKind);

        // Deactivating the patient hides every pack, even the usable ones.
        var record = await staff.GetFromJsonAsync<PatientView>($"/api/patients/{patientId}");
        using (
            var archived = await Send(
                staff,
                HttpMethod.Put,
                $"/api/patients/{patientId}/active",
                new ChangeActive(false, record!.Version)
            )
        )
        {
            Assert.Equal(HttpStatusCode.OK, archived.StatusCode);
        }

        using var afterArchive = await visitor.GetAsync($"/api/public/patient-portal/{s.Slug}/packs");
        Assert.Equal(HttpStatusCode.OK, afterArchive.StatusCode);
        Assert.Empty((await afterArchive.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray());
    }

    [PostgresFact]
    public async Task Portal_packs_require_the_session_and_the_matching_clinic_slug()
    {
        var s = await ConfigureBookingAsync();
        var email = $"packs-edge-{Guid.NewGuid():N}@example.invalid";
        var packsPath = $"/api/public/patient-portal/{s.Slug}/packs";

        using var anonymous = Anonymous();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(packsPath)).StatusCode);

        using var visitor = await AuthenticatePortalVisitorAsync(Anonymous(), s.Slug, email);
        using var empty = await visitor.GetAsync(packsPath);
        Assert.Equal(HttpStatusCode.OK, empty.StatusCode);
        Assert.True(empty.Headers.CacheControl?.NoStore);
        Assert.Empty((await empty.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray());

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await visitor.GetAsync("/api/public/patient-portal/slug-inexistente/packs")).StatusCode
        );

        // A second clinic of the same organization: the session is bound to the first clinic,
        // so its slug answers 401 and never exposes the other clinic's packs.
        var otherSlug = await CreateOtherClinicWithBookingAsync();
        using var foreign = await visitor.GetAsync($"/api/public/patient-portal/{otherSlug}/packs");
        Assert.Equal(HttpStatusCode.Unauthorized, foreign.StatusCode);
    }

    [PostgresFact]
    public async Task Portal_packs_never_follow_a_booking_reassigned_to_another_patient()
    {
        var s = await ConfigureBookingAsync();
        using var staff = s.Staff;
        var email = $"packs-reassign-{Guid.NewGuid():N}@example.invalid";
        using var visitor = await AuthenticatePortalVisitorAsync(Anonymous(), s.Slug, email);
        var ownerId = await PortalOwnerIdAsync(email);
        var submittedPatient = await BindOwnerToPatientAsync(s, ownerId, email);

        // Staff approves the portal request onto an existing record with a different mailbox.
        var otherPatient = await CreatedId(
            staff,
            "/api/patients",
            new
            {
                name = "Paciente Reatribuído",
                email = $"outra-pessoa-{Guid.NewGuid():N}@example.invalid",
                phone = (string?)null,
            }
        );
        var article = await Article(staff, "Pack Reatribuído");
        await Template(staff, article, 5);
        Assert.Equal(HttpStatusCode.Created, (await Sell(staff, article, otherPatient)).StatusCode);

        var pending = await PendingRequestAsync(staff, submittedPatient);
        using var approved = await OnlineBookingTests.Send(
            staff,
            HttpMethod.Post,
            $"/api/online-booking/requests/{pending.Id}/approve",
            new { existingPatientId = otherPatient },
            version: pending.Version
        );
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);

        // The appointment now points at the other patient, but that mailbox is not the account's:
        // the portal owner must not see that patient's packs.
        using var response = await visitor.GetAsync($"/api/public/patient-portal/{s.Slug}/packs");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty((await response.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray());
    }

    [PostgresFact]
    public async Task Portal_packs_match_the_patient_email_ignoring_case_and_whitespace()
    {
        var s = await ConfigureBookingAsync();
        using var staff = s.Staff;
        var tag = Guid.NewGuid().ToString("N");
        var accountEmail = $"packs-case-{tag}@example.pt";
        var patientEmail = $"  Packs-Case-{tag}@EXAMPLE.PT  ";
        using var visitor = await AuthenticatePortalVisitorAsync(Anonymous(), s.Slug, accountEmail);
        var ownerId = await PortalOwnerIdAsync(accountEmail);
        var patientId = await BindOwnerToPatientAsync(s, ownerId, patientEmail);

        var article = await Article(staff, "Pack Portal Maiúsculas");
        await Template(staff, article, 3);
        Assert.Equal(HttpStatusCode.Created, (await Sell(staff, article, patientId)).StatusCode);

        using var response = await visitor.GetAsync($"/api/public/patient-portal/{s.Slug}/packs");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var items = (await response.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();
        var pack = Assert.Single(items);
        Assert.Equal("Pack Portal Maiúsculas", pack.GetProperty("packName").GetString());
    }

    [PostgresFact]
    public async Task Portal_packs_disappear_when_the_patient_is_anonymized()
    {
        var s = await ConfigureBookingAsync();
        using var staff = s.Staff;
        var email = $"packs-anon-{Guid.NewGuid():N}@example.invalid";
        using var visitor = await AuthenticatePortalVisitorAsync(Anonymous(), s.Slug, email);
        var ownerId = await PortalOwnerIdAsync(email);
        var patientId = await BindOwnerToPatientAsync(s, ownerId, email);

        var article = await Article(staff, "Pack Portal Anonimizado");
        await Template(staff, article, 5);
        var sale = await Sell(staff, article, patientId);
        Assert.Equal(HttpStatusCode.Created, sale.StatusCode);
        var saleId = (await sale.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        using var before = await visitor.GetAsync($"/api/public/patient-portal/{s.Slug}/packs");
        Assert.Single((await before.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray());

        // The pending request still counts as an upcoming appointment and an active pack blocks
        // erasure, so decline the request and void the sale before anonymizing.
        var pending = await PendingRequestAsync(staff, patientId);
        using var cancelled = await OnlineBookingTests.Send(
            staff,
            HttpMethod.Post,
            $"/api/appointments/{pending.Id}/cancel",
            null,
            version: pending.Version
        );
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        using var voided = await Void(staff, saleId);
        Assert.Equal(HttpStatusCode.OK, voided.StatusCode);

        var record = await staff.GetFromJsonAsync<PatientView>($"/api/patients/{patientId}");
        using var anonymized = await Send(
            staff,
            HttpMethod.Post,
            $"/api/patients/{patientId}/anonymize",
            new { confirmName = record!.Name, version = record.Version }
        );
        Assert.Equal(HttpStatusCode.NoContent, anonymized.StatusCode);

        using var after = await visitor.GetAsync($"/api/public/patient-portal/{s.Slug}/packs");
        Assert.Equal(HttpStatusCode.OK, after.StatusCode);
        Assert.Empty((await after.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray());
    }

    [Fact]
    public async Task Portal_packs_answer_404_for_a_slug_without_the_online_booking_module()
    {
        using var root = new ControllerTests.ControllerFactory();
        const string slug = "sem-modulo";
        const string licensedSlug = "gabinete";
        var licensedOrg = root.ClinicId;
        var unlicensedOrg = Guid.NewGuid();
        var booking = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        booking
            .Setup(x => x.FindPublicAccessBySlugAsync(licensedSlug, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PublicBookingTarget(root.ClinicId, licensedOrg));
        booking
            .Setup(x => x.FindPublicAccessBySlugAsync(slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PublicBookingTarget(root.ClinicId, unlicensedOrg));
        var modules = new Mock<IOrganizationModules>(MockBehavior.Strict);
        modules
            .Setup(x =>
                x.HasModuleAsync(licensedOrg, OnlineBookingModule.Code, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(true);
        modules
            .Setup(x =>
                x.HasModuleAsync(unlicensedOrg, OnlineBookingModule.Code, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(false);
        var token = new string('a', 43);
        var identity = new Mock<IPatientPortalIdentity>(MockBehavior.Strict);
        identity
            .Setup(x => x.RedeemLinkAsync(root.ClinicId, token, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PatientPortalCredential("account", "stamp", "pessoa@example.invalid"));
        identity.Setup(x => x.IsCurrentAsync(root.ClinicId, "account", "stamp")).ReturnsAsync(true);
        using var factory = root.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IOnlineBookingRepository>();
                services.AddSingleton(booking.Object);
                services.RemoveAll<IOrganizationModules>();
                services.AddSingleton(modules.Object);
                services.RemoveAll<IPatientPortalIdentity>();
                services.AddSingleton(identity.Object);
            })
        );
        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );

        // The licensed slug issues the portal cookie; the unlicensed one is indistinguishable 404.
        var csrf = await client.GetFromJsonAsync<CsrfTokenView>("/api/auth/csrf");
        using var redeemRequest = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/patient-portal/session/{licensedSlug}/redeem"
        )
        {
            Content = JsonContent.Create(new { token }),
        };
        redeemRequest.Headers.Add("X-CSRF-TOKEN", csrf!.Token);
        using var redeem = await client.SendAsync(redeemRequest);
        Assert.Equal(HttpStatusCode.NoContent, redeem.StatusCode);

        using var packs = await client.GetAsync($"/api/public/patient-portal/{slug}/packs");
        Assert.Equal(HttpStatusCode.NotFound, packs.StatusCode);
    }

    private HttpClient Anonymous()
    {
        return fixture.Client();
    }

    private static async Task<(Guid Id, int Version)> PendingRequestAsync(HttpClient staff, Guid patientId)
    {
        var items = await staff.GetFromJsonAsync<JsonElement[]>("/api/online-booking/requests");
        var item = items!.Single(x => x.GetProperty("patientId").GetGuid() == patientId);
        return (item.GetProperty("id").GetGuid(), item.GetProperty("version").GetInt32());
    }

    private async Task<string> ServiceNameAsync(Guid serviceId)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.Services.Where(x => x.Id == serviceId).Select(x => x.Name).SingleAsync();
    }

    private async Task<HttpClient> AuthenticatePortalVisitorAsync(
        HttpClient visitor,
        string slug,
        string email
    )
    {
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

        using var redeem = await Send(
            visitor,
            HttpMethod.Post,
            $"/api/patient-portal/session/{slug}/redeem",
            new { token }
        );
        Assert.Equal(HttpStatusCode.NoContent, redeem.StatusCode);
        return visitor;
    }

    private async Task<string> PortalOwnerIdAsync(string email)
    {
        var account = PatientPortalIdentity.AccountName(fixture.ClinicId, email, HashKey);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.Users.Where(x => x.UserName == account).Select(x => x.Id).SingleAsync();
    }

    private async Task<Guid> BindOwnerToPatientAsync(BookingSetup s, string ownerId, string? email = null)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var portal = scope.ServiceProvider.GetRequiredService<PublicBookingApplicationService>();
        var target = await portal.ResolveAsync(s.Slug, default);
        await portal.RequestAsync(
            target,
            new OnlineBookingRequest(
                s.Service,
                s.Practitioner,
                s.Slots[0].ToString("O"),
                "Titular Pack Fictício",
                "918200001",
                email,
                true
            ),
            Guid.NewGuid().ToString("N"),
            ownerId,
            default
        );
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db
            .Appointments.Where(x =>
                x.ClinicId == fixture.ClinicId && x.PortalRequestOwnerId == ownerId && x.Origin == "Online"
            )
            .Select(x => x.PatientId)
            .SingleAsync();
    }

    private async Task AddClinicBPackAsync(Guid patientId)
    {
        var marker = Guid.NewGuid().ToString("N")[..8];
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var organization = await db
            .ClinicOrganizations.Where(x => x.ClinicId == fixture.ClinicId)
            .Select(x => x.OrganizationId)
            .SingleAsync();
        var clinicB = new Clinic(Guid.NewGuid(), $"Gabinete packs B {marker}");
        var article = new Article(clinicB.Id, $"Pack B {marker}", 50m, 23m, ArticleKind.Product);
        var template = new SessionPackTemplate(clinicB.Id, article.Id, null, 3, null);
        var sale = Sale.Create(
            clinicB.Id,
            [(article, 1)],
            PaymentMethod.Cash,
            patientId,
            "teste",
            DateTimeOffset.UtcNow,
            Guid.NewGuid().ToString("N")
        );
        var pack = new PatientSessionPack(
            clinicB.Id,
            patientId,
            template.Id,
            sale.Id,
            sale.Lines[0].Id,
            $"Pack Portal Outra Clinica {marker}",
            null,
            3,
            DateTimeOffset.UtcNow,
            null
        );
        db.AddRange(clinicB, new ClinicOrganization(clinicB.Id, organization), article, template, sale, pack);
        await db.SaveChangesAsync();
    }

    private async Task<string> CreateOtherClinicWithBookingAsync()
    {
        var marker = Guid.NewGuid().ToString("N")[..8];
        var slug = "packs-b-" + marker;
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var organization = await db
            .ClinicOrganizations.Where(x => x.ClinicId == fixture.ClinicId)
            .Select(x => x.OrganizationId)
            .SingleAsync();
        var clinic = new Clinic(Guid.NewGuid(), $"Gabinete portal B {marker}");
        var service = new Service(clinic.Id, $"Serviço portal B {marker}", 30, 10);
        var settings = new OnlineBookingSettings(clinic.Id, slug);
        settings.Update(true, slug, 0, 180, [service.Id], null);
        db.AddRange(clinic, new ClinicOrganization(clinic.Id, organization), service, settings);
        await db.SaveChangesAsync();
        return slug;
    }

    private static async Task AdjustToZeroAsync(HttpClient staff, Guid patientId, string packName)
    {
        var packs = await staff.GetFromJsonAsync<JsonElement[]>($"/api/session-packs/patients/{patientId}");
        var pack = packs!
            .Single(x => x.GetProperty("name").GetString() == packName)
            .GetProperty("id")
            .GetGuid();
        var view = packs!.Single(x => x.GetProperty("id").GetGuid() == pack);
        using var adjusted = await Send(
            staff,
            HttpMethod.Post,
            $"/api/session-packs/{pack}/adjust",
            new
            {
                delta = -view.GetProperty("remainingSessions").GetInt32(),
                reason = "Consumido em teste",
                version = view.GetProperty("version").GetInt32(),
            }
        );
        Assert.Equal(HttpStatusCode.OK, adjusted.StatusCode);
    }

    private async Task ExpirePackAsync(HttpClient staff, Guid patientId, string packName)
    {
        var packs = await staff.GetFromJsonAsync<JsonElement[]>($"/api/session-packs/patients/{patientId}");
        var packId = packs!
            .Single(x => x.GetProperty("name").GetString() == packName)
            .GetProperty("id")
            .GetGuid();
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        // Time travel is the only way to reach an already-expired pack: validity days start at 1.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE \"PatientSessionPacks\" SET \"ExpiresAtUtc\" = CURRENT_TIMESTAMP - interval '1 day' WHERE \"Id\" = {packId}"
        );
    }

    private async Task<BookingSetup> ConfigureBookingAsync()
    {
        var staff = await Login();
        var marker = Guid.NewGuid().ToString("N")[..8];
        var serviceId = await CreatedId(
            staff,
            "/api/services",
            new
            {
                name = $"Consulta packs {marker}",
                durationMinutes = 30,
                price = 30m,
            }
        );

        var day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7);
        while (day.DayOfWeek != DayOfWeek.Monday)
        {
            day = day.AddDays(1);
        }

        var practitionerId = await FixtureStaffProvisioning.PractitionerAsync(fixture, $"Packs {marker}");
        using (
            var hours = await Send(
                staff,
                HttpMethod.Put,
                $"/api/practitioners/{practitionerId}/availability",
                new AvailabilityDefinition(
                    true,
                    [new WeeklyWindow((int)day.DayOfWeek, 9 * 60, 12 * 60)],
                    [],
                    0
                )
            )
        )
        {
            Assert.Equal(HttpStatusCode.OK, hours.StatusCode);
        }

        var slug = "packs-" + marker;
        var currentSettings = await staff.GetAsync("/api/online-booking/settings");
        var settingsVersion =
            currentSettings.StatusCode == HttpStatusCode.OK
                ? (await currentSettings.Content.ReadFromJsonAsync<OnlineBookingSettingsView>())!.Version
                : 0;
        using (
            var putSettings = await Send(
                staff,
                HttpMethod.Put,
                "/api/online-booking/settings",
                new SaveOnlineBookingSettings(true, slug, 1, 30, [serviceId], null, settingsVersion)
            )
        )
        {
            Assert.Equal(HttpStatusCode.OK, putSettings.StatusCode);
        }

        using var visitor = Anonymous();
        var slots = await visitor.GetFromJsonAsync<JsonElement[]>(
            $"/api/public/booking/{slug}/slots?serviceId={serviceId}&practitionerId={practitionerId}&date={day:yyyy-MM-dd}"
        );
        Assert.NotNull(slots);
        var starts = slots.Select(x => x.GetProperty("startsAt").GetDateTimeOffset()).Order().ToArray();
        Assert.NotEmpty(starts);
        return new BookingSetup(staff, slug, serviceId, practitionerId, day, starts);
    }

    private async Task<HttpClient> Login()
    {
        var client = fixture.Client();
        using var login = await Send(
            client,
            HttpMethod.Post,
            "/api/auth/login",
            new { username = "admin", password = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        return client;
    }

    private static async Task<Guid> CreatedId(HttpClient client, string url, object body)
    {
        using var response = await Send(client, HttpMethod.Post, url, body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<Guid> NewPatient(HttpClient client, string name)
    {
        return await CreatedId(client, "/api/patients", new { name, phone = (string?)null });
    }

    private static async Task<Guid> Article(HttpClient client, string name)
    {
        return await CreatedId(
            client,
            "/api/articles",
            new
            {
                name,
                price = 50m,
                taxRate = 23m,
                kind = "Product",
            }
        );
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

    private static Task<HttpResponseMessage> Sell(HttpClient client, Guid article, Guid patientId)
    {
        return Send(
            client,
            HttpMethod.Post,
            "/api/sales",
            new
            {
                method = "Cash",
                patientId,
                items = new[] { new { articleId = article, quantity = 1 } },
            },
            Guid.NewGuid().ToString("N")
        );
    }

    private static Task<HttpResponseMessage> Void(HttpClient client, Guid sale)
    {
        return Send(client, HttpMethod.Post, $"/api/sales/{sale}/void", new { reason = "Anulação de teste" });
    }

    private static async Task<HttpResponseMessage> Send(
        HttpClient client,
        HttpMethod method,
        string url,
        object? body,
        string? key = null
    )
    {
        var request = new HttpRequestMessage(method, url)
        {
            Content = body is null ? null : JsonContent.Create(body),
        };
        request.Headers.Add("X-CSRF-TOKEN", await CsrfTokenAsync(client, url));
        if (key is not null)
        {
            request.Headers.Add("Idempotency-Key", key);
        }

        return await client.SendAsync(request);
    }

    // Portal endpoints authenticate with their own scheme; the antiforgery token comes from the
    // portal session, falling back to /api/auth/csrf for anonymous calls like redeem.
    private static async Task<string?> CsrfTokenAsync(HttpClient client, string url)
    {
        var segments = url.Split('?', '#')[0].Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length >= 4 && segments[0] == "api" && segments[1] == "patient-portal")
        {
            var session = await client.GetAsync($"/api/patient-portal/session/{segments[3]}");
            if (session.IsSuccessStatusCode)
            {
                var view = await session.Content.ReadFromJsonAsync<PatientPortalSessionView>();
                if (!string.IsNullOrEmpty(view?.Token))
                {
                    return view.Token;
                }
            }
        }

        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        return csrf.GetProperty("token").GetString();
    }
}
