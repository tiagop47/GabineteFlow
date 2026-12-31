using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class DailySummaryTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly DateTimeOffset Day0 = new(2032, 6, 15, 12, 0, 0, TimeSpan.Zero);
    private const string Day = "2032-06-15";

    private sealed class Clock(DateTimeOffset instant) : TimeProvider
    {
        public DateTimeOffset Instant { get; set; } = instant;

        public override DateTimeOffset GetUtcNow()
        {
            return Instant;
        }
    }

    [PostgresFact]
    public async Task Daily_summary_splits_revenue_sessions_and_clients_like_the_cash_register()
    {
        var clock = new Clock(Day0);
        await using var factory = fixture.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton<TimeProvider>(clock))
        );
        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        using (
            var login = await Send(
                client,
                HttpMethod.Post,
                "/api/auth/login",
                new { username = "admin", password = fixture.Password }
            )
        )
        {
            Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        }

        // A movement of another establishment of the same organization must never leak in.
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var organization = await db
                .ClinicOrganizations.Where(x => x.ClinicId == fixture.ClinicId)
                .Select(x => x.OrganizationId)
                .SingleAsync();
            var other = new Clinic(Guid.NewGuid(), "Outra loja");
            db.Clinics.Add(other);
            db.ClinicOrganizations.Add(new ClinicOrganization(other.Id, organization));
            db.CashMovements.Add(
                CashMovement.Create(
                    other.Id,
                    CashMovementType.Income,
                    PaymentMethod.Cash,
                    999m,
                    "Movimento de outro gabinete",
                    "teste",
                    Day0,
                    cashDate: DateOnly.Parse(Day)
                )
            );
            await db.SaveChangesAsync();
        }

        var patient = (
            await Created(
                client,
                "/api/patients",
                new { name = "Paciente " + Guid.NewGuid().ToString("N")[..8] }
            )
        )
            .GetProperty("id")
            .GetGuid();
        var service = (
            await Created(
                client,
                "/api/services",
                new
                {
                    name = "Sessão " + Guid.NewGuid().ToString("N")[..8],
                    durationMinutes = 30,
                    price = 35m,
                }
            )
        ).GetProperty("id").GetGuid();
        var practitioner = await Practitioner("Profissional " + Guid.NewGuid().ToString("N")[..8]);

        var packArticle = (
            await Created(
                client,
                "/api/articles",
                new
                {
                    name = "Pack " + Guid.NewGuid().ToString("N")[..8],
                    price = 50m,
                    taxRate = 23m,
                    kind = "Product",
                }
            )
        ).GetProperty("id").GetGuid();
        using (
            var template = await Send(
                client,
                HttpMethod.Post,
                "/api/session-packs/templates",
                new { articleId = packArticle, sessionCount = 4 }
            )
        )
        {
            Assert.Equal(HttpStatusCode.Created, template.StatusCode);
        }

        var article = (
            await Created(
                client,
                "/api/articles",
                new
                {
                    name = "Creme " + Guid.NewGuid().ToString("N")[..8],
                    price = 10m,
                    taxRate = 23m,
                    kind = "Product",
                }
            )
        ).GetProperty("id").GetGuid();

        // One session paid individually and one consumed from the pack.
        var first = await Appointment(client, patient, service, practitioner, Day0.AddDays(1).AddHours(1));
        using (
            var paid = await Send(
                client,
                HttpMethod.Post,
                "/api/cash-register/movements",
                new
                {
                    appointmentId = first,
                    type = "Income",
                    method = "Cash",
                    amount = 35m,
                    description = "Pagamento da consulta",
                }
            )
        )
        {
            Assert.Equal(HttpStatusCode.Created, paid.StatusCode);
        }

        // Pack purchase counts as session revenue and must exist before a session is settled from it.
        using (
            var sold = await Send(
                client,
                HttpMethod.Post,
                "/api/sales",
                new
                {
                    method = "Cash",
                    patientId = patient,
                    items = new[] { new { articleId = packArticle, quantity = 1 } },
                },
                Guid.NewGuid().ToString("N")
            )
        )
        {
            Assert.Equal(HttpStatusCode.Created, sold.StatusCode);
        }

        var second = await Appointment(client, patient, service, practitioner, Day0.AddDays(1).AddHours(3));
        using (
            var settled = await Send(
                client,
                HttpMethod.Post,
                $"/api/appointments/{second}/settle-pack",
                new { packId = (Guid?)null },
                Guid.NewGuid().ToString("N")
            )
        )
        {
            Assert.Equal(HttpStatusCode.OK, settled.StatusCode);
        }

        // The article sale is voided the same day.
        var saleId = (await Sold(client, "Card", patient, [(article, 2)])).GetProperty("id").GetGuid();
        await Sold(client, "MbWay", null, [(article, 1)]);
        using (
            var voided = await Send(
                client,
                HttpMethod.Post,
                $"/api/sales/{saleId}/void",
                new { reason = "Engano" }
            )
        )
        {
            Assert.Equal(HttpStatusCode.OK, voided.StatusCode);
        }

        using var summary = await client.GetAsync($"/api/cash-register/summary?date={Day}");
        Assert.Equal(HttpStatusCode.OK, summary.StatusCode);
        var cash = await summary.Content.ReadFromJsonAsync<JsonElement>();

        using var response = await client.GetAsync($"/api/reports/daily-summary?date={Day}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(
            "no-store",
            response.Headers.CacheControl?.ToString(),
            StringComparison.OrdinalIgnoreCase
        );
        var report = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(Day, report.GetProperty("date").GetString());
        var revenue = report.GetProperty("revenue");
        Assert.Equal(10m, revenue.GetProperty("articles").GetDecimal());
        Assert.Equal(85m, revenue.GetProperty("sessions").GetDecimal());
        Assert.Equal(0m, revenue.GetProperty("other").GetDecimal());
        Assert.Equal(cash.GetProperty("totalIncome").GetDecimal(), revenue.GetProperty("total").GetDecimal());
        Assert.Equal(95m, revenue.GetProperty("total").GetDecimal());

        var sessions = report.GetProperty("sessions");
        Assert.Equal(1, sessions.GetProperty("individual").GetInt32());
        Assert.Equal(1, sessions.GetProperty("pack").GetInt32());
        Assert.Equal(2, sessions.GetProperty("total").GetInt32());

        var byClient = report.GetProperty("byClient").EnumerateArray().ToList();
        Assert.Equal(2, byClient.Count);
        var own = Assert.Single(
            byClient,
            x =>
                x.GetProperty("patientId").ValueKind == JsonValueKind.String
                && x.GetProperty("patientId").GetGuid() == patient
        );
        Assert.Equal(patient, own.GetProperty("patientId").GetGuid());
        Assert.Equal(85m, own.GetProperty("total").GetDecimal());
        var lines = own.GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal(4, lines.Count);
        Assert.Contains(lines, x => x.GetProperty("amount").GetDecimal() == 35m);
        Assert.Contains(lines, x => x.GetProperty("amount").GetDecimal() == 50m);
        Assert.Contains(
            lines,
            x => x.GetProperty("quantity").GetInt32() == 2 && x.GetProperty("amount").GetDecimal() == 20m
        );
        Assert.Contains(lines, x => x.GetProperty("amount").GetDecimal() == -20m);

        var anonymous = Assert.Single(
            byClient,
            x => x.GetProperty("patientId").ValueKind == JsonValueKind.Null
        );
        Assert.Equal("Sem cliente", anonymous.GetProperty("patientName").GetString());
        var anonymousLine = Assert.Single(anonymous.GetProperty("lines").EnumerateArray());
        Assert.Equal(10m, anonymousLine.GetProperty("amount").GetDecimal());
        Assert.Equal(10m, anonymous.GetProperty("total").GetDecimal());
    }

    [PostgresTheory]
    [InlineData("cancel", 1, false, 0)]
    [InlineData("no-show", 3, false, 1)]
    [InlineData("cancel", 5, true, 1)]
    public async Task Daily_summary_counts_pack_movements_on_their_own_day(
        string transition,
        int dayOffset,
        bool nextDay,
        int originalDaySessions
    )
    {
        var consumedAt = Day0.AddDays(dayOffset).AddHours(nextDay ? 10 : 0);
        var clock = new Clock(consumedAt);
        await using var factory = fixture.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton<TimeProvider>(clock))
        );
        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        using (
            var login = await Send(
                client,
                HttpMethod.Post,
                "/api/auth/login",
                new { username = "admin", password = fixture.Password }
            )
        )
        {
            Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        }

        var patient = (
            await Created(
                client,
                "/api/patients",
                new { name = "Paciente " + Guid.NewGuid().ToString("N")[..8] }
            )
        )
            .GetProperty("id")
            .GetGuid();
        var service = (
            await Created(
                client,
                "/api/services",
                new
                {
                    name = "Sessão " + Guid.NewGuid().ToString("N")[..8],
                    durationMinutes = 30,
                    price = 35m,
                }
            )
        ).GetProperty("id").GetGuid();
        var practitioner = await Practitioner("Profissional " + Guid.NewGuid().ToString("N")[..8]);

        var packArticle = (
            await Created(
                client,
                "/api/articles",
                new
                {
                    name = "Pack " + Guid.NewGuid().ToString("N")[..8],
                    price = 50m,
                    taxRate = 23m,
                    kind = "Product",
                }
            )
        ).GetProperty("id").GetGuid();
        using (
            var template = await Send(
                client,
                HttpMethod.Post,
                "/api/session-packs/templates",
                new { articleId = packArticle, sessionCount = 4 }
            )
        )
        {
            Assert.Equal(HttpStatusCode.Created, template.StatusCode);
        }

        using (
            var sold = await Send(
                client,
                HttpMethod.Post,
                "/api/sales",
                new
                {
                    method = "Cash",
                    patientId = patient,
                    items = new[] { new { articleId = packArticle, quantity = 1 } },
                },
                Guid.NewGuid().ToString("N")
            )
        )
        {
            Assert.Equal(HttpStatusCode.Created, sold.StatusCode);
        }

        var appointment = await Appointment(client, patient, service, practitioner, consumedAt.AddHours(1));
        using (
            var settled = await Send(
                client,
                HttpMethod.Post,
                $"/api/appointments/{appointment}/settle-pack",
                new { packId = (Guid?)null },
                Guid.NewGuid().ToString("N")
            )
        )
        {
            Assert.Equal(HttpStatusCode.OK, settled.StatusCode);
        }

        var details = await client.GetFromJsonAsync<JsonElement>($"/api/appointments/{appointment}");
        var version = details.GetProperty("appointment").GetProperty("version").GetInt32();
        await AssertDailySummary(consumedAt, 1);
        clock.Instant = consumedAt.AddHours(2);
        using (
            var changed = await Send(
                client,
                HttpMethod.Post,
                $"/api/appointments/{appointment}/{transition}",
                new { },
                version: $"\"{version}\""
            )
        )
        {
            Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        }

        await AssertDailySummary(consumedAt, originalDaySessions);
        if (nextDay)
        {
            await AssertDailySummary(clock.Instant, -1);
        }

        var pack = Assert.Single(
            (await client.GetFromJsonAsync<JsonElement[]>($"/api/session-packs/patients/{patient}"))!
        );
        var noShow = transition == "no-show";
        Assert.Equal(noShow ? 3 : 4, pack.GetProperty("remainingSessions").GetInt32());
        Assert.Equal(noShow ? 1 : 0, pack.GetProperty("consumedSessions").GetInt32());
        Assert.Equal(
            noShow ? 0 : 1,
            pack.GetProperty("entries")
                .EnumerateArray()
                .Count(x => x.GetProperty("kind").GetString() == "Restore")
        );

        async Task AssertDailySummary(DateTimeOffset day, int sessions)
        {
            var date = day.ToString("yyyy-MM-dd");
            var report = await client.GetFromJsonAsync<JsonElement>(
                $"/api/reports/daily-summary?date={date}"
            );
            var cash = await client.GetFromJsonAsync<JsonElement>($"/api/cash-register/summary?date={date}");
            Assert.Equal(
                cash.GetProperty("totalIncome").GetDecimal(),
                report.GetProperty("revenue").GetProperty("total").GetDecimal()
            );
            Assert.Equal(sessions, report.GetProperty("sessions").GetProperty("pack").GetInt32());
            Assert.Equal(sessions, report.GetProperty("sessions").GetProperty("total").GetInt32());
        }
    }

    [PostgresFact]
    public async Task Daily_summary_is_admin_only_validates_the_date_and_answers_empty_days()
    {
        using var admin = await Login("admin");
        using var reception = await Login("reception");

        using (var denied = await reception.GetAsync($"/api/reports/daily-summary?date={Day}"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        }

        using (var badDate = await admin.GetAsync("/api/reports/daily-summary?date=ontem"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badDate.StatusCode);
        }

        using var empty = await admin.GetAsync("/api/reports/daily-summary?date=2030-01-05");
        Assert.Equal(HttpStatusCode.OK, empty.StatusCode);
        Assert.Contains(
            "no-store",
            empty.Headers.CacheControl?.ToString(),
            StringComparison.OrdinalIgnoreCase
        );
        var report = await empty.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0m, report.GetProperty("revenue").GetProperty("total").GetDecimal());
        Assert.Equal(0, report.GetProperty("sessions").GetProperty("total").GetInt32());
        Assert.Empty(report.GetProperty("byClient").EnumerateArray());
    }

    private async Task<Guid> Practitioner(string name)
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
        return practitioner.Id;
    }

    private static async Task<Guid> Appointment(
        HttpClient client,
        Guid patient,
        Guid service,
        Guid practitioner,
        DateTimeOffset startsAt
    )
    {
        using var created = await Send(
            client,
            HttpMethod.Post,
            "/api/appointments",
            new
            {
                patientId = patient,
                serviceId = service,
                practitionerId = practitioner,
                startsAt = startsAt.ToString("O"),
            },
            Guid.NewGuid().ToString("N")
        );
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        return (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<JsonElement> Sold(
        HttpClient client,
        string method,
        Guid? patientId,
        (Guid Article, int Quantity)[] items
    )
    {
        using var sold = await Send(
            client,
            HttpMethod.Post,
            "/api/sales",
            new
            {
                method,
                patientId,
                items = items.Select(x => new { articleId = x.Article, quantity = x.Quantity }),
            },
            Guid.NewGuid().ToString("N")
        );
        Assert.Equal(HttpStatusCode.Created, sold.StatusCode);
        return await sold.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> Created(HttpClient client, string url, object body)
    {
        using var response = await Send(client, HttpMethod.Post, url, body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<HttpClient> Login(string user)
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

    private static async Task<HttpResponseMessage> Send(
        HttpClient client,
        HttpMethod method,
        string url,
        object body,
        string? key = null,
        string? version = null
    )
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        if (key is not null)
        {
            request.Headers.Add("Idempotency-Key", key);
        }

        if (version is not null)
        {
            request.Headers.Add("If-Match", version);
        }

        return await client.SendAsync(request);
    }
}
