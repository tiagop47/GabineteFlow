using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Mappers;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Abstractions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpsPolicy;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;

namespace GabineteFlow.Api.Integration.Tests;

// Exercises real routing, controllers, JSON, CSRF and middleware without requiring PostgreSQL.
public sealed class ControllerTests
{
    [Theory]
    [InlineData("/api/patients", "{\"name\":\"Teste\",\"unexpected\":true}")]
    [InlineData(
        "/api/cash-register/movements",
        "{\"type\":0,\"method\":\"Cash\",\"amount\":1,\"description\":\"Teste\"}"
    )]
    [InlineData(
        "/api/cash-register/movements",
        "{\"type\":\"Income\",\"method\":0,\"amount\":1,\"description\":\"Teste\"}"
    )]
    [InlineData(
        "/api/cash-register/movements",
        "{\"type\":\"0\",\"method\":\"Cash\",\"amount\":1,\"description\":\"Teste\"}"
    )]
    public async Task Json_rejects_unknown_fields_and_numeric_enums_before_business_queries(
        string route,
        string body
    )
    {
        using var factory = new ControllerFactory();
        using var client = factory.Client();
        using var response = await SendRaw(client, HttpMethod.Post, route, body);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        factory.Repository.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("30", "25.50")]
    [InlineData("\"30\"", "\"25.50\"")]
    public async Task Json_reads_number_tokens_or_strings_and_returns_typed_numbers(
        string duration,
        string price
    )
    {
        using var factory = new ControllerFactory();
        factory
            .Repository.Setup(x =>
                x.AddServiceAsync(
                    It.Is<Service>(s => s.DurationMinutes == 30 && s.Price == 25.50m),
                    "actor",
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(Task.CompletedTask);
        using var client = factory.Client();
        using var response = await SendRaw(
            client,
            HttpMethod.Post,
            "/api/services",
            $"{{\"name\":\"Consulta\",\"durationMinutes\":{duration},\"price\":{price}}}"
        );
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.NotEqual(Guid.Empty, json.GetProperty("id").GetGuid());
        Assert.Equal(JsonValueKind.Number, json.GetProperty("price").ValueKind);
        Assert.Equal(25.50m, json.GetProperty("price").GetDecimal());
        Assert.Equal(30, json.GetProperty("durationMinutes").GetInt32());
        factory.Repository.VerifyAll();
    }

    [Fact]
    public void Every_controller_can_resolve_its_dependencies_from_the_application_host()
    {
        using var factory = new ControllerFactory();
        using var scope = factory.Services.CreateScope();
        var controllers = typeof(Program)
            .Assembly.GetTypes()
            .Where(type =>
                !type.IsAbstract && typeof(Microsoft.AspNetCore.Mvc.ControllerBase).IsAssignableFrom(type)
            );
        foreach (var controller in controllers)
        {
            Assert.NotNull(ActivatorUtilities.CreateInstance(scope.ServiceProvider, controller));
        }
    }

    [Fact]
    public async Task Communications_writes_have_a_dedicated_rate_limit_with_retry_after()
    {
        using var factory = new ControllerFactory();
        using var client = factory.Client();
        // Malformed bodies are refused after the limiter counted them: no database is needed.
        for (var i = 0; i < 30; i++)
        {
            using var counted = await SendRaw(
                client,
                HttpMethod.Put,
                "/api/communications/settings",
                "not json"
            );
            Assert.NotEqual(HttpStatusCode.TooManyRequests, counted.StatusCode);
        }

        using var limited = await SendRaw(client, HttpMethod.Put, "/api/communications/settings", "not json");
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.NotNull(limited.Headers.RetryAfter);
        factory.Repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Only_admins_change_communication_settings_and_templates()
    {
        using var factory = new ControllerFactory();
        using var client = factory.Client();
        client.DefaultRequestHeaders.Remove("X-Test-Role");
        client.DefaultRequestHeaders.Add("X-Test-Role", "Reception");
        using var settings = await SendRaw(client, HttpMethod.Put, "/api/communications/settings", "{}");
        Assert.Equal(HttpStatusCode.Forbidden, settings.StatusCode);
        using var template = await SendRaw(client, HttpMethod.Post, "/api/communications/templates", "{}");
        Assert.Equal(HttpStatusCode.Forbidden, template.StatusCode);
        factory.Repository.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("Reception")]
    [InlineData("Practitioner")]
    public async Task Only_admins_can_manage_patient_archives(string role)
    {
        using var factory = new ControllerFactory();
        using var client = factory.Client();
        client.DefaultRequestHeaders.Remove("X-Test-Role");
        client.DefaultRequestHeaders.Add("X-Test-Role", role);
        using var page = await client.GetAsync("/api/patients/page?archived=true");
        Assert.Equal(HttpStatusCode.Forbidden, page.StatusCode);
        using var archive = await SendRaw(
            client,
            HttpMethod.Put,
            $"/api/patients/{Guid.NewGuid()}/active",
            """{"active":false,"version":1}"""
        );
        Assert.Equal(HttpStatusCode.Forbidden, archive.StatusCode);
        factory.Repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Patient_archive_validates_csrf_and_returns_current_state_and_version()
    {
        using var factory = new ControllerFactory();
        var patient = new Patient(factory.ClinicId, "Paciente de teste", DateTimeOffset.UnixEpoch);
        patient.Archive(DateTimeOffset.UnixEpoch);
        var route = $"/api/patients/{patient.Id}/active";
        using var client = factory.Client();
        using var missingToken = await client.PutAsJsonAsync(route, new ChangeActive(false, 1));
        Assert.Equal(HttpStatusCode.BadRequest, missingToken.StatusCode);
        factory.Repository.VerifyNoOtherCalls();

        factory
            .Repository.Setup(r =>
                r.SetPatientActiveAsync(
                    new ClinicContext(factory.ClinicId, "actor"),
                    patient.Id,
                    new ChangeActive(false, 1),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(patient);
        using var response = await SendRaw(client, HttpMethod.Put, route, """{"active":false,"version":1}""");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var archived = Assert.IsType<PatientView>(await response.Content.ReadFromJsonAsync<PatientView>());
        Assert.True(archived.IsArchived);
        Assert.False(archived.Active);
        Assert.Equal(2, archived.Version);
        factory.Repository.VerifyAll();
    }

    [Theory]
    [InlineData(HttpStatusCode.PreconditionFailed)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task Patient_archive_maps_version_and_scope_failures(HttpStatusCode expected)
    {
        using var factory = new ControllerFactory();
        var id = Guid.NewGuid();
        factory
            .Repository.Setup(r =>
                r.SetPatientActiveAsync(
                    new ClinicContext(factory.ClinicId, "actor"),
                    id,
                    new ChangeActive(true, 1),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(
                expected == HttpStatusCode.NotFound ? new NotFoundException() : new StaleVersionException()
            );
        using var client = factory.Client();
        using var response = await SendRaw(
            client,
            HttpMethod.Put,
            $"/api/patients/{id}/active",
            """{"active":true,"version":1}"""
        );
        Assert.Equal(expected, response.StatusCode);
        factory.Repository.VerifyAll();
    }

    private static async Task<HttpResponseMessage> SendRaw(
        HttpClient client,
        HttpMethod method,
        string url,
        string body
    )
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        var request = new HttpRequestMessage(method, url)
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        return await client.SendAsync(request);
    }

    [Theory]
    [InlineData("patients", 0)]
    [InlineData("services", 101)]
    [InlineData("practitioners", -1)]
    public async Task Paginated_lists_reject_invalid_sizes_without_accessing_the_repository(
        string resource,
        int pageSize
    )
    {
        using var factory = new ControllerFactory();
        using var client = factory.Client();
        using var response = await client.GetAsync($"/api/{resource}/page?pageSize={pageSize}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        factory.Repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Service_pages_return_metadata_and_require_admin()
    {
        using var factory = new ControllerFactory();
        var item = new Service(factory.ClinicId, "Consulta", 30, 25);
        factory
            .Repository.Setup(r =>
                r.ServicesPageAsync(factory.ClinicId, "Consulta", 2, 10, null, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(new PagedResult<ServiceView>([item.ToDto()], 2, 10, 11));
        using var client = factory.Client();
        using var response = await client.GetAsync("/api/services/page?query=Consulta&page=2&pageSize=10");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var page = await response.Content.ReadFromJsonAsync<PagedResult<ServiceView>>();
        Assert.Equal(11, page!.TotalCount);
        Assert.Equal(2, page.TotalPages);
        Assert.Equal(item.Id, Assert.Single(page.Items).Id);
        client.DefaultRequestHeaders.Remove("X-Test-Role");
        client.DefaultRequestHeaders.Add("X-Test-Role", "Reception");
        using var forbidden = await client.GetAsync("/api/services/page");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }

    [Theory]
    [InlineData("172.30.74.2", "172.30.74.2", 200)]
    [InlineData("172.30.74.2", "192.0.2.10", 307)]
    [InlineData(null, "127.0.0.1", 307)]
    public async Task Forwarded_https_is_accepted_only_from_the_configured_proxy(
        string? trustedProxy,
        string remoteAddress,
        int expectedStatus
    )
    {
        using var factory = new ControllerFactory(trustedProxy);
        using var client = factory.Client();
        var response = await factory.Server.SendAsync(context =>
        {
            context.Connection.RemoteIpAddress = IPAddress.Parse(remoteAddress);
            context.Request.Scheme = "http";
            context.Request.Host = new HostString("localhost");
            context.Request.Path = "/health/live";
            context.Request.Headers["X-Forwarded-Proto"] = "https";
            context.Request.Headers["X-Forwarded-For"] = "203.0.113.5";
        });
        Assert.Equal(expectedStatus, response.Response.StatusCode);
    }

    [Fact]
    public async Task Missing_login_credentials_keep_unauthorized_response()
    {
        using var factory = new ControllerFactory();
        using var client = factory.Client();
        using var response = await Send(client, "/api/auth/login", new LoginRequest(null, null));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        factory.Repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Patient_create_keeps_location_and_json_contract()
    {
        using var factory = new ControllerFactory();
        factory
            .Repository.Setup(r => r.GetOrganizationIdAsync(factory.ClinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(factory.ClinicId);
        factory
            .Repository.Setup(r =>
                r.AddPatientAsync(
                    It.IsAny<Patient>(),
                    null,
                    new ClinicContext(factory.ClinicId, "actor"),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(Task.CompletedTask);
        using var client = factory.Client();
        using var response = await Send(
            client,
            "/api/patients",
            new CreatePatient(" Ana ", "ana@example.com")
        );
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<PatientView>();
        Assert.Equal("Ana", result!.Name);
        Assert.Equal(factory.ClinicId, result.OrganizationId);
        Assert.Equal($"/api/patients/{result.Id}", response.Headers.Location!.ToString());
        factory.Repository.Verify(
            r =>
                r.AddPatientAsync(
                    It.IsAny<Patient>(),
                    null,
                    new ClinicContext(factory.ClinicId, "actor"),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Theory]
    [InlineData("domain", HttpStatusCode.BadRequest)]
    [InlineData("missing", HttpStatusCode.NotFound)]
    [InlineData("conflict", HttpStatusCode.Conflict)]
    [InlineData("stale", HttpStatusCode.PreconditionFailed)]
    [InlineData("xd", HttpStatusCode.ServiceUnavailable)]
    [InlineData("unexpected", HttpStatusCode.InternalServerError)]
    public async Task Middleware_translates_errors_without_exposing_internal_details(
        string error,
        HttpStatusCode expected
    )
    {
        using var factory = new ControllerFactory();
        Exception exception = error switch
        {
            "domain" => new DomainException("Invalid input"),
            "missing" => new NotFoundException(),
            "conflict" => new ConflictException("Conflict"),
            "stale" => new StaleVersionException(),
            "xd" => new XdUnavailableException(),
            _ => new InvalidOperationException("private internal detail"),
        };
        factory
            .Repository.Setup(r =>
                r.GetPatientAsync(factory.ClinicId, It.IsAny<Guid>(), It.IsAny<CancellationToken>())
            )
            .ThrowsAsync(exception);
        using var client = factory.Client();
        using var response = await client.GetAsync($"/api/patients/{Guid.NewGuid()}");
        Assert.Equal(expected, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((int)expected, json.GetProperty("status").GetInt32());
        Assert.True(json.TryGetProperty("traceId", out _));
        Assert.DoesNotContain("private internal detail", json.ToString());
    }

    [Theory]
    [InlineData("actor")]
    [InlineData("other-actor")]
    [InlineData(null)]
    public async Task Csrf_returns_the_identity_used_to_issue_the_token(string? userId)
    {
        using var factory = new ControllerFactory();
        using var client = factory.Client();
        client.DefaultRequestHeaders.Add("X-Test-Identity", userId ?? "anonymous");
        using var response = await client.GetAsync("/api/auth/csrf");
        response.EnsureSuccessStatusCode();
        Assert.True(response.Headers.CacheControl?.NoStore);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("token").GetString()));
        Assert.Equal(userId, body.GetProperty("userId").GetString());
    }

    [Fact]
    public async Task Appointment_replay_preserves_etag_and_string_status()
    {
        using var factory = new ControllerFactory();
        var id = Guid.NewGuid();
        var patient = Guid.NewGuid();
        var item = Guid.NewGuid();
        var practitioner = Guid.NewGuid();
        var start = DateTimeOffset.UtcNow;
        factory
            .Repository.Setup(r =>
                r.ReplayAsync(
                    It.IsAny<ClinicContext>(),
                    "key",
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                new CreatedAppointment(
                    new AppointmentView(
                        id,
                        patient,
                        "Ana",
                        item,
                        "Consulta",
                        practitioner,
                        "Maria",
                        start,
                        start.AddMinutes(30),
                        20,
                        AppointmentStatus.Confirmed,
                        2,
                        null
                    ),
                    true
                )
            );
        using var client = factory.Client();
        using var response = await Send(
            client,
            "/api/appointments",
            new ScheduleAppointment(patient, item, practitioner, start.ToString("O")),
            "key"
        );
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("\"2\"", response.Headers.ETag!.ToString());
        Assert.Equal("true", response.Headers.GetValues("Idempotency-Replayed").Single());
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Confirmed", json.GetProperty("status").GetString());
        Assert.Equal(id, json.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Admin_actions_require_admin_and_mutations_require_csrf()
    {
        using var factory = new ControllerFactory();
        using var client = factory.Client();
        using var noCsrf = await client.PostAsJsonAsync("/api/patients", new CreatePatient("Ana"));
        Assert.Equal(HttpStatusCode.BadRequest, noCsrf.StatusCode);
        client.DefaultRequestHeaders.Remove("X-Test-Role");
        client.DefaultRequestHeaders.Add("X-Test-Role", "Reception");
        using var forbidden = await Send(client, "/api/services", new CreateService("Consulta", 30, 20));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        factory.Repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Invalid_json_and_missing_if_match_are_rejected_without_repository_calls()
    {
        using var factory = new ControllerFactory();
        using var client = factory.Client();
        using var invalid = await Send(
            client,
            "/api/services",
            new
            {
                name = "Consulta",
                durationMinutes = "wrong",
                price = 20,
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var missingVersion = await Send(client, $"/api/appointments/{Guid.NewGuid()}/confirm", null);
        Assert.Equal(HttpStatusCode.BadRequest, missingVersion.StatusCode);
        factory.Repository.VerifyNoOtherCalls();
    }

    private static async Task<HttpResponseMessage> Send(
        HttpClient client,
        string path,
        object? body,
        string? key = null
    )
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = body is null ? null : JsonContent.Create(body),
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        if (key is not null)
        {
            request.Headers.Add("Idempotency-Key", key);
        }

        return await client.SendAsync(request);
    }

    internal sealed class ControllerFactory(string? trustedProxy = null) : WebApplicationFactory<Program>
    {
        private readonly HttpContextAccessor _requestContext = new();
        public Guid ClinicId { get; } = Guid.NewGuid();
        public Mock<IClinicRepository> Repository { get; } = new(MockBehavior.Strict);
        private Mock<IXdCustomerLinkRepository> XdLinks { get; } = new(MockBehavior.Strict);

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Setup:InitializeOnStart", "false");
            builder.UseSetting("Clinic:Id", ClinicId.ToString());
            builder.UseSetting("ConnectionStrings:Clinic", "Host=localhost;Database=unused;Username=unused");
            if (trustedProxy is not null)
            {
                builder.UseSetting("Proxy:KnownProxies:0", trustedProxy);
            }

            builder.UseSetting(
                "DataProtection:Path",
                Path.Combine(Path.GetTempPath(), "gabineteflow-test-keys")
            );
            builder.UseSetting(
                "Communications:RecipientHashKey",
                "test-only-portal-hmac-key-at-least-32-chars"
            );
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<IHttpContextAccessor>(_requestContext);
                // No database here: senders, recovery and retention would only retry and log in a loop.
                services.RemoveAll<Microsoft.Extensions.Hosting.IHostedService>();
                // The real error store would wait about 4 s per failed request for the absent database before
                // swallowing the failure; a store that records nothing gives the same response at once.
                services.RemoveAll<Admin.Core.Abstractions.IPlatformErrorService>();
                services.AddSingleton(Mock.Of<Admin.Core.Abstractions.IPlatformErrorService>());
                services.Configure<HttpsRedirectionOptions>(options => options.HttpsPort = 443);
                services.RemoveAll<IClinicRepository>();
                services.AddSingleton(Repository.Object);
                services.RemoveAll<IWorkspaceCatalogRepository>();
                services.AddSingleton<IWorkspaceCatalogRepository>(Repository.Object);
                services.RemoveAll<IPatientRepository>();
                services.AddSingleton<IPatientRepository>(Repository.Object);
                services.RemoveAll<IAppointmentRepository>();
                services.AddSingleton<IAppointmentRepository>(Repository.Object);
                services.RemoveAll<ICashRegisterRepository>();
                services.AddSingleton<ICashRegisterRepository>(Repository.Object);
                services.RemoveAll<IClinicalRecordsRepository>();
                services.AddSingleton<IClinicalRecordsRepository>(Repository.Object);
                services.RemoveAll<IReportsRepository>();
                services.AddSingleton<IReportsRepository>(Repository.Object);
                services.RemoveAll<IXdCustomerLinkRepository>();
                services.AddSingleton(XdLinks.Object);
                var rights = new Mock<IEstablishmentAccessService>();
                rights
                    .Setup(x =>
                        x.ResolveContextAsync("actor", It.IsAny<Guid?>(), It.IsAny<CancellationToken>())
                    )
                    .Returns(
                        (string user, Guid? id, CancellationToken ct) =>
                        {
                            var http = _requestContext.HttpContext;
                            return Task.FromResult(
                                new EstablishmentAccessResult(
                                    EstablishmentAccessStatus.Authorized,
                                    new EstablishmentExecutionContext(
                                        ClinicId,
                                        ClinicId,
                                        user,
                                        http?.User.FindFirstValue(ClaimTypes.Role) ?? "Practitioner",
                                        new HashSet<string> { "Core", "Communications", "SmartScheduling" }
                                    )
                                )
                            );
                        }
                    );
                services.RemoveAll<IEstablishmentAccessService>();
                services.AddSingleton(rights.Object);
                // No admin database here: the public store chooser resolves an empty installation scope.
                services.RemoveAll<IPublicStoreDirectory>();
                services.AddSingleton<IPublicStoreDirectory>(new EmptyPublicStoreDirectory());
                services
                    .AddAuthentication(o =>
                    {
                        o.DefaultAuthenticateScheme = "Test";
                        o.DefaultChallengeScheme = "Test";
                        o.DefaultForbidScheme = "Test";
                    })
                    .AddScheme<AuthenticationSchemeOptions, TestAuthentication>("Test", _ => { });
                services.AddSingleton(new TestClinic(ClinicId));
            });
        }

        public HttpClient Client()
        {
            var client = CreateClient(
                new WebApplicationFactoryClientOptions
                {
                    BaseAddress = new Uri("https://localhost"),
                    AllowAutoRedirect = false,
                }
            );
            client.DefaultRequestHeaders.Add("X-Test-Role", "Admin");
            return client;
        }
    }

    private sealed record TestClinic(Guid Id);

    private sealed class EmptyPublicStoreDirectory : IPublicStoreDirectory
    {
        public Task<PublicStoreScope?> GetScopeAsync(CancellationToken ct)
        {
            return Task.FromResult<PublicStoreScope?>(null);
        }

        public Task<bool> IsActiveAsync(Guid establishmentId, CancellationToken ct)
        {
            return Task.FromResult(true);
        }
    }

    private sealed class TestAuthentication(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        TestClinic clinic
    ) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var userId = Request.Headers.TryGetValue("X-Test-Identity", out var identityHeader)
                ? identityHeader.ToString()
                : "actor";
            if (userId == "anonymous")
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var identity = new ClaimsIdentity(
                new[]
                {
                    new Claim(ClaimTypes.NameIdentifier, userId),
                    new Claim(ClaimTypes.Name, "Test"),
                    new Claim(ClaimTypes.Role, Request.Headers["X-Test-Role"].ToString()),
                    new Claim("clinic_id", clinic.Id.ToString()),
                },
                Scheme.Name
            );
            if (Request.Headers.ContainsKey("X-Test-Must-Change-Password"))
            {
                identity.AddClaim(new Claim(Application.Security.PasswordPolicy.MustChangeClaim, "true"));
            }

            return Task.FromResult(
                AuthenticateResult.Success(
                    new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)
                )
            );
        }
    }
}
