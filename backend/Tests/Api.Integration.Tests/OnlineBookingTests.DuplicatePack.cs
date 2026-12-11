using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

public sealed partial class OnlineBookingTests
{
    [PostgresFact]
    public async Task Approving_with_an_existing_patient_keeps_the_online_patient_with_a_sold_pack_active()
    {
        var setup = await Configure(practitioners: 1);
        using var visitor = await AuthenticatePortalVisitorAsync(Anonymous(), setup.Slug, PortalEmail());
        const string phone = "917000063";
        var existing = await NewPatient(setup.Staff, "Cliente Habitual Pack", phone);
        var slot = (await Slots(visitor, setup, null))[0];
        using (var created = await Request(visitor, setup, slot, null, phone))
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var request = Assert.Single(await PendingFrom(setup, phone));
        var provisional = request.GetProperty("patientId").GetGuid();
        await SellDuplicatePackAsync(setup.Staff, provisional);
        using var approved = await Send(
            setup.Staff,
            HttpMethod.Post,
            $"/api/online-booking/requests/{request.GetProperty("id").GetGuid()}/approve",
            new { existingPatientId = existing },
            version: request.GetProperty("version").GetInt32()
        );
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        Assert.Equal(
            existing,
            (await approved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("patientId").GetGuid()
        );

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.True((await db.Patients.SingleAsync(x => x.Id == provisional)).Active);
        Assert.Equal(
            3,
            (await db.PatientSessionPacks.SingleAsync(x => x.PatientId == provisional)).RemainingSessions
        );
    }

    private static async Task SellDuplicatePackAsync(HttpClient client, Guid patient)
    {
        using var article = await Send(
            client,
            HttpMethod.Post,
            "/api/articles",
            new
            {
                name = $"Pack duplicado {Guid.NewGuid():N}",
                price = 30m,
                taxRate = 23m,
                kind = "Service",
            }
        );
        Assert.Equal(HttpStatusCode.Created, article.StatusCode);
        var articleId = (await article.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var template = await Send(
            client,
            HttpMethod.Post,
            "/api/session-packs/templates",
            new { articleId, sessionCount = 3 }
        );
        Assert.Equal(HttpStatusCode.Created, template.StatusCode);
        using var sale = await Send(
            client,
            HttpMethod.Post,
            "/api/sales",
            new
            {
                patientId = patient,
                method = "Card",
                items = new[] { new { articleId, quantity = 1 } },
            },
            key: Guid.NewGuid().ToString("N")
        );
        Assert.Equal(HttpStatusCode.Created, sale.StatusCode);
    }
}
