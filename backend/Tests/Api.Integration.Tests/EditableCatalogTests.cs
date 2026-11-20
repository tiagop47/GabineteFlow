using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class EditableCatalogTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static async Task<HttpResponseMessage> Send(
        HttpClient client,
        HttpMethod method,
        string path,
        object body
    )
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        return await client.SendAsync(request);
    }

    private async Task<HttpClient> Login(string user = "admin")
    {
        var client = fixture.Client();
        var response = await Send(
            client,
            HttpMethod.Post,
            "/api/auth/login",
            new { username = user, password = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return client;
    }

    [PostgresFact]
    public async Task Edits_persist_reject_stale_versions_and_validate_type_scope_and_role()
    {
        using var client = await Login();
        var typeResponse = await Send(
            client,
            HttpMethod.Post,
            "/api/catalog-types",
            new CreateCatalogType("Service", "Consulta")
        );
        Assert.Equal(HttpStatusCode.Created, typeResponse.StatusCode);
        var type = (await typeResponse.Content.ReadFromJsonAsync<CatalogTypeView>())!;
        var serviceResponse = await Send(
            client,
            HttpMethod.Post,
            "/api/services",
            new CreateService("Inicial", 30, 25, type.Id)
        );
        var service = (await serviceResponse.Content.ReadFromJsonAsync<ServiceView>())!;
        var change = new UpdateService("Atualizado", 60, 50, type.Id, service.Version);
        var update = await Send(client, HttpMethod.Put, $"/api/services/{service.Id}", change);
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        var saved = (await update.Content.ReadFromJsonAsync<ServiceView>())!;
        Assert.Equal("Atualizado", saved.Name);
        Assert.Equal(service.Version + 1, saved.Version);
        Assert.Equal(
            HttpStatusCode.PreconditionFailed,
            (await Send(client, HttpMethod.Put, $"/api/services/{service.Id}", change)).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (
                await Send(
                    client,
                    HttpMethod.Post,
                    "/api/practitioners",
                    new CreatePractitioner("Ana", type.Id)
                )
            ).StatusCode
        );

        var patientResponse = await Send(
            client,
            HttpMethod.Post,
            "/api/patients",
            new CreatePatient("Paciente")
        );
        var patient = (await patientResponse.Content.ReadFromJsonAsync<PatientView>())!;
        var patientChange = new UpdatePatient("Novo nome", "novo@example.com", "123", "456", patient.Version);
        Assert.Equal(
            HttpStatusCode.OK,
            (await Send(client, HttpMethod.Put, $"/api/patients/{patient.Id}", patientChange)).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.PreconditionFailed,
            (await Send(client, HttpMethod.Put, $"/api/patients/{patient.Id}", patientChange)).StatusCode
        );
        Assert.Equal(
            "novo@example.com",
            (await client.GetFromJsonAsync<PatientView>($"/api/patients/{patient.Id}"))!.Email
        );

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var otherClinic = new Clinic(Guid.NewGuid(), "Outro", "Europe/Lisbon");
        var otherType = new CatalogType(otherClinic.Id, "Service", "Outro tipo");
        var otherPatient = new Patient(otherClinic.Id, "Outro paciente", DateTimeOffset.UtcNow);
        db.AddRange(otherClinic, otherType, otherPatient);
        await db.SaveChangesAsync();
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (
                await Send(
                    client,
                    HttpMethod.Post,
                    "/api/services",
                    new CreateService("Inválido", 30, 10, otherType.Id)
                )
            ).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await Send(client, HttpMethod.Put, $"/api/patients/{otherPatient.Id}", patientChange)).StatusCode
        );
        Assert.True(
            await db.AuditEntries.AnyAsync(x =>
                x.ClinicId == fixture.ClinicId && x.Action == "Service.Updated"
            )
        );

        using var reception = await Login("reception");
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await Send(reception, HttpMethod.Put, $"/api/services/{service.Id}", change)).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (
                await Send(
                    reception,
                    HttpMethod.Post,
                    "/api/catalog-types",
                    new CreateCatalogType("Service", "Negado")
                )
            ).StatusCode
        );
    }

    [PostgresFact]
    public async Task Cash_summary_translates_to_sql_and_returns_manual_and_patient_movements_in_order()
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var patient = new Patient(fixture.ClinicId, "Caixa teste", DateTimeOffset.UtcNow);
        var at = new DateTimeOffset(2026, 10, 17, 12, 0, 0, TimeSpan.Zero);
        var first = CashMovement.Create(
            fixture.ClinicId,
            CashMovementType.Float,
            PaymentMethod.Cash,
            20,
            "Fundo",
            "teste",
            at
        );
        var last = CashMovement.Create(
            fixture.ClinicId,
            CashMovementType.Income,
            PaymentMethod.Cash,
            30,
            "Consulta",
            "teste",
            at.AddMinutes(1),
            patientId: patient.Id
        );
        db.AddRange(patient, first, last);
        await db.SaveChangesAsync();
        using var client = await Login();
        var response = await client.GetAsync("/api/cash-register/summary?date=2026-10-17");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var summary = (
            await response.Content.ReadFromJsonAsync<CashRegisterSummary>(
                new JsonSerializerOptions(JsonSerializerDefaults.Web)
                {
                    Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
                }
            )
        )!;
        Assert.Equal(50, summary.ExpectedCashDrawer);
        Assert.Equal(new[] { last.Id, first.Id }, summary.Movements.Select(x => x.Id));
        Assert.Equal(patient.Name, summary.Movements[0].PatientName);
        Assert.Null(summary.Movements[1].PatientName);
    }
}
