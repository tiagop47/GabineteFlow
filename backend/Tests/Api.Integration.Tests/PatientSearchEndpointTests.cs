using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Mappers;
using GabineteFlow.Domain.Entities;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class PatientSearchEndpointTests
{
    [Fact]
    public async Task Post_patients_search_returns_paged_results_and_enforces_archived_and_employee_rules()
    {
        using var factory = new ControllerTests.ControllerFactory();
        var patient = new Patient(
            factory.ClinicId,
            "Ana Sintética",
            DateTimeOffset.UtcNow,
            phone: "912000001"
        ).ToDto();
        var expected = new PagedResult<PatientView>([patient], 1, 10, 1);
        factory
            .Repository.Setup(x =>
                x.PatientsPageAsync(factory.ClinicId, "Ana", 1, 10, It.IsAny<CancellationToken>(), false)
            )
            .ReturnsAsync(expected);
        factory
            .Repository.Setup(x =>
                x.PatientsPageAsync(factory.ClinicId, "", 2, 10, It.IsAny<CancellationToken>(), true)
            )
            .ReturnsAsync(new PagedResult<PatientView>([], 2, 10, 0));

        using var admin = factory.Client();
        using var searchResponse = await SendPost(
            admin,
            "/api/patients/search",
            new
            {
                query = "Ana",
                page = 1,
                pageSize = 10,
            }
        );
        Assert.Equal(HttpStatusCode.OK, searchResponse.StatusCode);
        var body = await searchResponse.Content.ReadFromJsonAsync<PagedResult<PatientView>>();
        Assert.NotNull(body);
        Assert.Equal(patient.Id, Assert.Single(body.Items).Id);
        Assert.Equal(1, body.TotalCount);

        using var adminArchived = await SendPost(
            admin,
            "/api/patients/search",
            new
            {
                query = "",
                page = 2,
                pageSize = 10,
                archived = true,
            }
        );
        Assert.Equal(HttpStatusCode.OK, adminArchived.StatusCode);

        using var reception = ClientWithRole(factory, "Reception");
        using var receptionArchived = await SendPost(
            reception,
            "/api/patients/search",
            new
            {
                query = "",
                page = 1,
                pageSize = 10,
                archived = true,
            }
        );
        Assert.Equal(HttpStatusCode.Forbidden, receptionArchived.StatusCode);

        using var practitioner = ClientWithRole(factory, "Practitioner");
        using var employeeDenied = await SendPost(
            practitioner,
            "/api/patients/search",
            new
            {
                query = "Ana",
                page = 1,
                pageSize = 10,
            }
        );
        Assert.Equal(HttpStatusCode.Forbidden, employeeDenied.StatusCode);

        // Deprecated GET remains functional for backwards compatibility.
        using var legacyGet = await admin.GetAsync("/api/patients/page?query=Ana&page=1&pageSize=10");
        Assert.Equal(HttpStatusCode.OK, legacyGet.StatusCode);
    }

    [Fact]
    public async Task Post_patients_search_rejects_unknown_fields_and_missing_csrf()
    {
        using var factory = new ControllerTests.ControllerFactory();
        using var admin = factory.Client();

        using var noCsrf = await admin.PostAsJsonAsync(
            "/api/patients/search",
            new
            {
                query = "Ana",
                page = 1,
                pageSize = 10,
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, noCsrf.StatusCode);

        using var unknownField = await SendPost(
            admin,
            "/api/patients/search",
            new
            {
                query = "Ana",
                page = 1,
                pageSize = 10,
                extra = true,
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, unknownField.StatusCode);
    }

    [Fact]
    public async Task Post_patient_options_search_allows_active_practitioner_and_blocks_without_profile()
    {
        var activeProfile = new ActiveStaffProfile(Guid.NewGuid(), Guid.NewGuid(), []);
        var resolver = new Mock<IActiveStaffProfileResolver>();
        resolver
            .Setup(x =>
                x.ResolveAsync("actor", It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(activeProfile);
        resolver
            .Setup(x =>
                x.ResolveAsync(
                    "no-profile",
                    It.IsAny<Guid>(),
                    It.IsAny<Guid?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync((ActiveStaffProfile?)null);

        using var baseFactory = new ControllerTests.ControllerFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IActiveStaffProfileResolver>();
                services.AddSingleton(resolver.Object);
            })
        );

        var active = new Patient(baseFactory.ClinicId, "Ana Ativa", DateTimeOffset.UtcNow).ToDto();
        var archived = new Patient(baseFactory.ClinicId, "Ana Inativa", DateTimeOffset.UtcNow);
        archived.Archive(DateTimeOffset.UtcNow);
        baseFactory
            .Repository.Setup(x =>
                x.SearchPatientsAsync(baseFactory.ClinicId, "Ana", 1, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync([active, archived.ToDto()]);

        using var practitioner = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        practitioner.DefaultRequestHeaders.Add("X-Test-Role", "Practitioner");

        using var shortQuery = await SendPost(
            practitioner,
            "/api/appointments/patient-options/search",
            new { query = "A" }
        );
        Assert.Equal(HttpStatusCode.OK, shortQuery.StatusCode);
        Assert.Empty((await shortQuery.Content.ReadFromJsonAsync<PatientOptionView[]>())!);

        using var search = await SendPost(
            practitioner,
            "/api/appointments/patient-options/search",
            new { query = "Ana" }
        );
        Assert.Equal(HttpStatusCode.OK, search.StatusCode);
        var options = await search.Content.ReadFromJsonAsync<PatientOptionView[]>();
        Assert.Equal(active.Id, Assert.Single(options!).Id);

        // Deprecated GET remains functional for compatibility.
        using var legacy = await practitioner.GetAsync("/api/appointments/patient-options?query=Ana");
        Assert.Equal(HttpStatusCode.OK, legacy.StatusCode);

        using var missingProfile = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        missingProfile.DefaultRequestHeaders.Add("X-Test-Role", "Practitioner");
        missingProfile.DefaultRequestHeaders.Add("X-Test-Identity", "no-profile");
        var missingRights = new Mock<IEstablishmentAccessService>();
        missingRights
            .Setup(x => x.ResolveContextAsync("no-profile", It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new EstablishmentAccessResult(
                    EstablishmentAccessStatus.Authorized,
                    new EstablishmentExecutionContext(
                        baseFactory.ClinicId,
                        baseFactory.ClinicId,
                        "no-profile",
                        "Practitioner",
                        new HashSet<string> { "Core" }
                    )
                )
            );
        using var noProfileFactory = factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IEstablishmentAccessService>();
                services.AddSingleton(missingRights.Object);
            })
        );
        using var noProfileClient = noProfileFactory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        noProfileClient.DefaultRequestHeaders.Add("X-Test-Role", "Practitioner");
        noProfileClient.DefaultRequestHeaders.Add("X-Test-Identity", "no-profile");
        using var denied = await SendPost(
            noProfileClient,
            "/api/appointments/patient-options/search",
            new { query = "Ana" }
        );
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    private static HttpClient ClientWithRole(ControllerTests.ControllerFactory factory, string role)
    {
        var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        client.DefaultRequestHeaders.Add("X-Test-Role", role);
        return client;
    }

    private static async Task<HttpResponseMessage> SendPost(HttpClient client, string path, object body)
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        return await client.SendAsync(request);
    }
}
