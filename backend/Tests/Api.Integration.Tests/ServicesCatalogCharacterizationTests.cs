using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace GabineteFlow.Api.Integration.Tests;

// Characterization of the current HTTP contract of the Services and Catalog Types endpoints: request and
// response JSON shapes, status codes, validation, versions and authorization. The contract refactor will move
// the DTOs away from these controllers, so the observable behaviour is pinned here before that change.
public sealed class ServicesCatalogCharacterizationTests(PostgresFixture fixture)
    : IClassFixture<PostgresFixture>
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

    private static async Task<Guid> Created(HttpResponseMessage response)
    {
        Assert.True(
            response.StatusCode == HttpStatusCode.Created,
            await response.Content.ReadAsStringAsync()
        );
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    [PostgresFact]
    public async Task Service_crud_and_lifecycle_pin_contract_status_codes_and_versions()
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
        using var createdResponse = await Send(
            client,
            HttpMethod.Post,
            "/api/services",
            new CreateService("Inicial", 30, 25, type.Id)
        );
        Assert.Equal(HttpStatusCode.Created, createdResponse.StatusCode);
        Assert.Equal("/api/services", createdResponse.Headers.Location!.ToString());
        var service = (await createdResponse.Content.ReadFromJsonAsync<ServiceView>())!;
        Assert.Equal(fixture.ClinicId, service.ClinicId);
        Assert.Equal(1, service.Version);
        Assert.True(service.Active);
        Assert.Equal(type.Id, service.TypeId.GetValueOrDefault());

        using var updateResponse = await Send(
            client,
            HttpMethod.Put,
            $"/api/services/{service.Id}",
            new UpdateService("Laser", 45, 40, type.Id, service.Version) { Description = "Depilação" }
        );
        Assert.Equal(HttpStatusCode.OK, updateResponse.StatusCode);
        var saved = (await updateResponse.Content.ReadFromJsonAsync<ServiceView>())!;
        Assert.Equal("Laser", saved.Name);
        Assert.Equal("Depilação", saved.Description);
        Assert.Equal(service.Version + 1, saved.Version);

        // Omitted optional members keep the stored values; explicit nulls clear them.
        using var kept = await Send(
            client,
            HttpMethod.Put,
            $"/api/services/{service.Id}",
            new
            {
                name = "Laser 2",
                durationMinutes = 45,
                price = 40,
                typeId = type.Id,
                version = saved.Version,
            }
        );
        Assert.Equal(HttpStatusCode.OK, kept.StatusCode);
        var keptService = (await kept.Content.ReadFromJsonAsync<ServiceView>())!;
        Assert.Equal("Depilação", keptService.Description);
        Assert.Equal(saved.Version + 1, keptService.Version);

        using var cleared = await Send(
            client,
            HttpMethod.Put,
            $"/api/services/{service.Id}",
            new UpdateService("Laser 3", 45, 40, type.Id, keptService.Version) { Description = null }
        );
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        var clearedService = (await cleared.Content.ReadFromJsonAsync<ServiceView>())!;
        Assert.Null(clearedService.Description);
        Assert.Equal(keptService.Version + 1, clearedService.Version);

        Assert.Equal(
            HttpStatusCode.PreconditionFailed,
            (
                await Send(
                    client,
                    HttpMethod.Put,
                    $"/api/services/{service.Id}",
                    new UpdateService("Laser", 45, 40, type.Id, service.Version)
                )
            ).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (
                await Send(
                    client,
                    HttpMethod.Put,
                    $"/api/services/{Guid.NewGuid()}",
                    new UpdateService("Laser", 45, 40, null, 1)
                )
            ).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (
                await Send(
                    client,
                    HttpMethod.Post,
                    "/api/services",
                    new CreateService("Inválido", 4, 25, type.Id)
                )
            ).StatusCode
        );
        // Ids of another clinic are out of scope and must not leak existence.
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var otherClinic = new Clinic(Guid.NewGuid(), "Outro", "Europe/Lisbon");
            var otherService = new Service(otherClinic.Id, "Outro", 30, 10);
            db.AddRange(otherClinic, otherService);
            await db.SaveChangesAsync();
            Assert.Equal(
                HttpStatusCode.NotFound,
                (
                    await Send(
                        client,
                        HttpMethod.Put,
                        $"/api/services/{otherService.Id}",
                        new
                        {
                            name = "X",
                            durationMinutes = 30,
                            price = 10,
                            typeId = (Guid?)null,
                            version = 1,
                        }
                    )
                ).StatusCode
            );
        }

        using var reception = await Login("reception");
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (
                await Send(
                    reception,
                    HttpMethod.Put,
                    $"/api/services/{service.Id}",
                    new UpdateService("Laser", 45, 40, type.Id, clearedService.Version)
                )
            ).StatusCode
        );

        using var deactivate = await Send(
            client,
            HttpMethod.Put,
            $"/api/services/{service.Id}/active",
            new ChangeActive(false, clearedService.Version)
        );
        Assert.Equal(HttpStatusCode.OK, deactivate.StatusCode);
        var deactivated = (await deactivate.Content.ReadFromJsonAsync<ServiceView>())!;
        Assert.False(deactivated.Active);
        Assert.Equal(clearedService.Version + 1, deactivated.Version);
        Assert.Equal(
            HttpStatusCode.PreconditionFailed,
            (
                await Send(
                    client,
                    HttpMethod.Put,
                    $"/api/services/{service.Id}/active",
                    new ChangeActive(false, clearedService.Version)
                )
            ).StatusCode
        );
    }

    [PostgresFact]
    public async Task Catalog_type_lifecycle_pins_contract_status_codes_and_versions()
    {
        using var client = await Login();
        using var createdResponse = await Send(
            client,
            HttpMethod.Post,
            "/api/catalog-types",
            new CreateCatalogType("Service", "Consulta de catálogo")
        );
        Assert.Equal(HttpStatusCode.Created, createdResponse.StatusCode);
        var type = (await createdResponse.Content.ReadFromJsonAsync<CatalogTypeView>())!;
        Assert.Equal($"/api/catalog-types/{type.Id}", createdResponse.Headers.Location!.ToString());
        Assert.Equal(1, type.Version);
        Assert.True(type.Active);

        using var updateResponse = await Send(
            client,
            HttpMethod.Put,
            $"/api/catalog-types/{type.Id}",
            new UpdateCatalogType("Laser", type.Version) { Description = "Depilação a laser" }
        );
        Assert.Equal(HttpStatusCode.OK, updateResponse.StatusCode);
        var saved = (await updateResponse.Content.ReadFromJsonAsync<CatalogTypeView>())!;
        Assert.Equal("Laser", saved.Name);
        Assert.Equal("Depilação a laser", saved.Description);
        Assert.Equal(type.Version + 1, saved.Version);

        Assert.Equal(
            HttpStatusCode.PreconditionFailed,
            (
                await Send(
                    client,
                    HttpMethod.Put,
                    $"/api/catalog-types/{type.Id}",
                    new UpdateCatalogType("Laser", type.Version)
                )
            ).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (
                await Send(
                    client,
                    HttpMethod.Put,
                    $"/api/catalog-types/{Guid.NewGuid()}",
                    new UpdateCatalogType("Laser", 1)
                )
            ).StatusCode
        );

        using var archive = await Send(
            client,
            HttpMethod.Put,
            $"/api/catalog-types/{type.Id}/active",
            new ChangeActive(false, saved.Version)
        );
        Assert.Equal(HttpStatusCode.OK, archive.StatusCode);
        var archived = (await archive.Content.ReadFromJsonAsync<CatalogTypeView>())!;
        Assert.False(archived.Active);
        Assert.Equal(saved.Version + 1, archived.Version);
        Assert.Equal(
            HttpStatusCode.PreconditionFailed,
            (
                await Send(
                    client,
                    HttpMethod.Put,
                    $"/api/catalog-types/{type.Id}/active",
                    new ChangeActive(false, saved.Version)
                )
            ).StatusCode
        );

        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var otherClinic = new Clinic(Guid.NewGuid(), "Outro", "Europe/Lisbon");
            var otherType = new CatalogType(otherClinic.Id, "Service", "Outro tipo");
            db.AddRange(otherClinic, otherType);
            await db.SaveChangesAsync();
            Assert.Equal(
                HttpStatusCode.NotFound,
                (
                    await Send(
                        client,
                        HttpMethod.Put,
                        $"/api/catalog-types/{otherType.Id}",
                        new { name = "X", version = 1 }
                    )
                ).StatusCode
            );
        }
    }
}

public sealed class ServicesCatalogJsonContractTests
{
    [Fact]
    public async Task Create_service_returns_the_documented_location_and_response_shape()
    {
        using var factory = new ControllerTests.ControllerFactory();
        factory
            .Repository.Setup(x =>
                x.AddServiceAsync(It.IsAny<Service>(), It.IsAny<string>(), It.IsAny<CancellationToken>())
            )
            .Returns(Task.CompletedTask);
        using var client = factory.Client();
        using var response = await Send(
            client,
            HttpMethod.Post,
            "/api/services",
            new CreateService("Consulta", 30, 25)
        );
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("/api/services", response.Headers.Location!.ToString());
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(factory.ClinicId, json.GetProperty("clinicId").GetGuid());
        Assert.Equal("Consulta", json.GetProperty("name").GetString());
        Assert.Equal(30, json.GetProperty("durationMinutes").GetInt32());
        Assert.Equal(JsonValueKind.Number, json.GetProperty("price").ValueKind);
        Assert.Equal(25m, json.GetProperty("price").GetDecimal());
        Assert.True(json.GetProperty("active").GetBoolean());
        Assert.Equal(1, json.GetProperty("version").GetInt32());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("typeId").ValueKind);
        Assert.Equal(JsonValueKind.Null, json.GetProperty("equipmentId").ValueKind);
        Assert.Equal(JsonValueKind.Null, json.GetProperty("description").ValueKind);
        factory.Repository.Verify(
            x =>
                x.AddServiceAsync(
                    It.Is<Service>(s => s.Name == "Consulta" && s.DurationMinutes == 30 && s.Price == 25m),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task Create_service_rejects_unknown_fields_and_invalid_values_without_writing()
    {
        using var factory = new ControllerTests.ControllerFactory();
        factory
            .Repository.Setup(x =>
                x.AddServiceAsync(It.IsAny<Service>(), It.IsAny<string>(), It.IsAny<CancellationToken>())
            )
            .Returns(Task.CompletedTask);
        using var client = factory.Client();
        // Positive control: the same body minus the rejected field is accepted and writes once.
        using var accepted = await Send(
            client,
            HttpMethod.Post,
            "/api/services",
            new CreateService("Consulta", 30, 25)
        );
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        using var unknown = await SendRaw(
            client,
            HttpMethod.Post,
            "/api/services",
            """{"name":"Consulta","durationMinutes":30,"price":25,"unexpected":true}"""
        );
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        using var invalid = await SendRaw(
            client,
            HttpMethod.Post,
            "/api/services",
            """{"name":"Consulta","durationMinutes":4,"price":25}"""
        );
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        factory.Repository.Verify(
            x => x.AddServiceAsync(It.IsAny<Service>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Once
        );
    }

    [Fact]
    public async Task Update_service_partial_semantics_keep_or_clear_optional_fields()
    {
        using var factory = new ControllerTests.ControllerFactory();
        var id = Guid.NewGuid();
        var entity = new Service(factory.ClinicId, "Laser", 30, 25);
        entity.Update("Láser", 45, 40, null, null, "Depilação");
        UpdateService? sent = null;
        factory
            .Repository.Setup(r =>
                r.UpdateServiceAsync(
                    It.IsAny<ClinicContext>(),
                    id,
                    It.IsAny<UpdateService>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<ClinicContext, Guid, UpdateService, CancellationToken>(
                (_, _, request, _) => sent = request
            )
            .ReturnsAsync(entity);
        using var client = factory.Client();
        using var kept = await SendRaw(
            client,
            HttpMethod.Put,
            $"/api/services/{id}",
            "{\"name\":\"Láser\",\"durationMinutes\":45,\"price\":40,\"typeId\":null,\"version\":1}"
        );
        Assert.Equal(HttpStatusCode.OK, kept.StatusCode);
        Assert.NotNull(sent);
        Assert.Equal("Láser", sent.Name);
        Assert.Equal(45, sent.DurationMinutes);
        Assert.Equal(40m, sent.Price);
        Assert.Null(sent.TypeId);
        Assert.Equal(1, sent.Version);
        Assert.False(sent.DescriptionSpecified);
        Assert.False(sent.EquipmentIdSpecified);
        Assert.Null(sent.EquipmentId);
        using var cleared = await Send(
            client,
            HttpMethod.Put,
            $"/api/services/{id}",
            new UpdateService("Láser", 45, 40, null, 2) { Description = null, EquipmentId = null }
        );
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.NotNull(sent);
        Assert.True(sent.DescriptionSpecified);
        Assert.Null(sent.Description);
        Assert.True(sent.EquipmentIdSpecified);
        Assert.Null(sent.EquipmentId);
    }

    [Fact]
    public async Task Update_service_translates_stale_and_missing_records()
    {
        using var factory = new ControllerTests.ControllerFactory();
        var id = Guid.NewGuid();
        var entity = new Service(factory.ClinicId, "Laser", 30, 25);
        factory
            .Repository.Setup(r =>
                r.UpdateServiceAsync(
                    It.IsAny<ClinicContext>(),
                    id,
                    It.Is<UpdateService>(request => request.Version == 1),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(entity);
        factory
            .Repository.Setup(r =>
                r.UpdateServiceAsync(
                    It.IsAny<ClinicContext>(),
                    id,
                    It.Is<UpdateService>(request => request.Version == 99),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new StaleVersionException());
        factory
            .Repository.Setup(r =>
                r.UpdateServiceAsync(
                    It.IsAny<ClinicContext>(),
                    id,
                    It.Is<UpdateService>(request => request.Version == 98),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new NotFoundException());
        using var client = factory.Client();
        using var stale = await Send(
            client,
            HttpMethod.Put,
            $"/api/services/{id}",
            new UpdateService("Láser", 45, 40, null, 99)
        );
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        using var missing = await Send(
            client,
            HttpMethod.Put,
            $"/api/services/{id}",
            new UpdateService("Láser", 45, 40, null, 98)
        );
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Set_service_active_translates_stale_versions_and_returns_the_updated_view()
    {
        using var factory = new ControllerTests.ControllerFactory();
        var id = Guid.NewGuid();
        var entity = new Service(factory.ClinicId, "Laser", 30, 25);
        entity.Deactivate();
        factory
            .Repository.Setup(r =>
                r.SetServiceActiveAsync(
                    It.IsAny<ClinicContext>(),
                    id,
                    It.Is<ChangeActive>(request => request.Version == 1),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(entity);
        factory
            .Repository.Setup(r =>
                r.SetServiceActiveAsync(
                    It.IsAny<ClinicContext>(),
                    id,
                    It.Is<ChangeActive>(request => request.Version == 5),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new StaleVersionException());
        using var client = factory.Client();
        using var ok = await Send(
            client,
            HttpMethod.Put,
            $"/api/services/{id}/active",
            new ChangeActive(false, 1)
        );
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var json = await ok.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(json.GetProperty("active").GetBoolean());
        Assert.Equal(2, json.GetProperty("version").GetInt32());
        using var stale = await Send(
            client,
            HttpMethod.Put,
            $"/api/services/{id}/active",
            new ChangeActive(false, 5)
        );
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
    }

    [Fact]
    public async Task Create_catalog_type_returns_the_documented_location_and_response_shape()
    {
        using var factory = new ControllerTests.ControllerFactory();
        factory
            .Repository.Setup(x =>
                x.AddCatalogTypeAsync(
                    It.IsAny<CatalogType>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(Task.CompletedTask);
        using var client = factory.Client();
        using var response = await Send(
            client,
            HttpMethod.Post,
            "/api/catalog-types",
            new CreateCatalogType("Service", "Consulta")
        );
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        var location = response.Headers.Location!;
        Assert.Equal($"/api/catalog-types/{json.GetProperty("id").GetGuid()}", location.ToString());
        Assert.Equal("Service", json.GetProperty("kind").GetString());
        Assert.Equal("Consulta", json.GetProperty("name").GetString());
        Assert.Equal(1, json.GetProperty("version").GetInt32());
        Assert.True(json.GetProperty("active").GetBoolean());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("description").ValueKind);
    }

    [Fact]
    public async Task Update_catalog_type_partial_semantics_and_error_translations()
    {
        using var factory = new ControllerTests.ControllerFactory();
        var id = Guid.NewGuid();
        var type = new CatalogType(factory.ClinicId, "Service", "Laser");
        UpdateCatalogType? sent = null;
        factory
            .Repository.Setup(r =>
                r.UpdateCatalogTypeAsync(
                    It.IsAny<ClinicContext>(),
                    id,
                    It.IsAny<UpdateCatalogType>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<ClinicContext, Guid, UpdateCatalogType, CancellationToken>(
                (_, _, request, _) => sent = request
            )
            .ReturnsAsync(type);
        factory
            .Repository.Setup(r =>
                r.UpdateCatalogTypeAsync(
                    It.IsAny<ClinicContext>(),
                    id,
                    It.Is<UpdateCatalogType>(request => request.Version == 99),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new StaleVersionException());
        using var client = factory.Client();
        using var kept = await SendRaw(
            client,
            HttpMethod.Put,
            $"/api/catalog-types/{id}",
            "{\"name\":\"Laser Avançado\",\"version\":2}"
        );
        Assert.Equal(HttpStatusCode.OK, kept.StatusCode);
        Assert.NotNull(sent);
        Assert.Equal("Laser Avançado", sent.Name);
        Assert.False(sent.DescriptionSpecified);
        using var cleared = await Send(
            client,
            HttpMethod.Put,
            $"/api/catalog-types/{id}",
            new UpdateCatalogType("Laser Avançado", 2) { Description = null }
        );
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.NotNull(sent);
        Assert.True(sent.DescriptionSpecified);
        Assert.Null(sent.Description);
        using var stale = await Send(
            client,
            HttpMethod.Put,
            $"/api/catalog-types/{id}",
            new UpdateCatalogType("Laser Avançado", 99)
        );
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
    }

    [Fact]
    public async Task Set_catalog_type_active_translates_stale_versions_and_returns_the_updated_view()
    {
        using var factory = new ControllerTests.ControllerFactory();
        var id = Guid.NewGuid();
        var type = new CatalogType(factory.ClinicId, "Service", "Laser");
        type.SetActive(false);
        factory
            .Repository.Setup(r =>
                r.SetCatalogTypeActiveAsync(
                    It.IsAny<ClinicContext>(),
                    id,
                    It.Is<ChangeActive>(request => request.Version == 1),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(type);
        factory
            .Repository.Setup(r =>
                r.SetCatalogTypeActiveAsync(
                    It.IsAny<ClinicContext>(),
                    id,
                    It.Is<ChangeActive>(request => request.Version == 5),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new StaleVersionException());
        using var client = factory.Client();
        using var ok = await Send(
            client,
            HttpMethod.Put,
            $"/api/catalog-types/{id}/active",
            new ChangeActive(false, 1)
        );
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var json = await ok.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(json.GetProperty("active").GetBoolean());
        Assert.Equal(2, json.GetProperty("version").GetInt32());
        using var stale = await Send(
            client,
            HttpMethod.Put,
            $"/api/catalog-types/{id}/active",
            new ChangeActive(false, 5)
        );
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
    }

    [Fact]
    public async Task Services_reads_follow_their_roles_but_writes_need_admin()
    {
        using var factory = new ControllerTests.ControllerFactory();
        factory
            .Repository.Setup(x => x.ListServicesAsync(factory.ClinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ServiceView>());
        factory
            .Repository.Setup(x =>
                x.AddServiceAsync(It.IsAny<Service>(), It.IsAny<string>(), It.IsAny<CancellationToken>())
            )
            .Returns(Task.CompletedTask);
        factory
            .Repository.Setup(x => x.ListCatalogTypesAsync(factory.ClinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<CatalogTypeView>());
        using var client = factory.Client();
        client.DefaultRequestHeaders.Remove("X-Test-Role");
        client.DefaultRequestHeaders.Add("X-Test-Role", "Reception");
        using var list = await client.GetAsync("/api/services");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        using var types = await client.GetAsync("/api/catalog-types");
        Assert.Equal(HttpStatusCode.OK, types.StatusCode);
        using var forbidden = await client.GetAsync("/api/services/page");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using var forbiddenCreate = await Send(
            client,
            HttpMethod.Post,
            "/api/services",
            new CreateService("Consulta", 30, 25)
        );
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenCreate.StatusCode);
        factory.Repository.Verify(
            x => x.AddServiceAsync(It.IsAny<Service>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never
        );

        client.DefaultRequestHeaders.Remove("X-Test-Role");
        client.DefaultRequestHeaders.Add("X-Test-Role", "Admin");
        using var adminCreate = await Send(
            client,
            HttpMethod.Post,
            "/api/services",
            new CreateService("Consulta", 30, 25)
        );
        Assert.Equal(HttpStatusCode.Created, adminCreate.StatusCode);
    }

    [Fact]
    public async Task Anonymous_requests_to_these_catalog_endpoints_are_unauthorized()
    {
        using var factory = new ControllerTests.ControllerFactory();
        using var client = factory.Client();
        client.DefaultRequestHeaders.Add("X-Test-Identity", "anonymous");
        using var services = await client.GetAsync("/api/services");
        Assert.Equal(HttpStatusCode.Unauthorized, services.StatusCode);
        using var types = await client.GetAsync("/api/catalog-types");
        Assert.Equal(HttpStatusCode.Unauthorized, types.StatusCode);
    }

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

    private static async Task<HttpResponseMessage> SendRaw(
        HttpClient client,
        HttpMethod method,
        string path,
        string body
    )
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        using var request = new HttpRequestMessage(method, path)
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        return await client.SendAsync(request);
    }
}
