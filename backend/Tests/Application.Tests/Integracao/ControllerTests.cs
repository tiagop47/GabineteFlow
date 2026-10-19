using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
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

namespace GabineteFlow.Application.Tests.Integracao;

// Exercises real routing, controllers, JSON, CSRF and middleware without requiring PostgreSQL.
public sealed class ControllerTests
{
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
            Assert.NotNull(ActivatorUtilities.CreateInstance(scope.ServiceProvider, controller));
    }

    [Fact]
    public async Task Communications_have_a_dedicated_rate_limit_with_retry_after()
    {
        using var factory = new ControllerFactory();
        using var client = factory.Client();
        for (var i = 0; i < 30; i++)
        {
            using var blocked = await Send(
                client,
                "/api/communications/send-test",
                new
                {
                    channel = "sms",
                    recipient = "+351912345678",
                    message = "Never send",
                }
            );
            Assert.Equal(HttpStatusCode.ServiceUnavailable, blocked.StatusCode);
        }
        using var limited = await Send(
            client,
            "/api/communications/send-test",
            new
            {
                channel = "sms",
                recipient = "+351912345678",
                message = "Never send",
            }
        );
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.NotNull(limited.Headers.RetryAfter);
        factory.Repository.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("sms")]
    [InlineData("email")]
    public async Task Repeated_parallel_communication_requests_never_report_delivery_or_write_work(
        string channel
    )
    {
        using var factory = new ControllerFactory();
        using var client = factory.Client();
        // Establish the antiforgery cookie before issuing simultaneous requests.
        await client.GetAsync("/api/auth/csrf");
        var responses = await Task.WhenAll(
            Enumerable
                .Range(0, 12)
                .Select(_ =>
                    Send(
                        client,
                        "/api/communications/send-test",
                        new
                        {
                            channel,
                            recipient = "test@example.invalid",
                            message = "Never send this",
                            mode = "Live",
                            origin = "delivery-webhook",
                            depth = 0,
                        },
                        "same-business-event"
                    )
                )
        );
        foreach (var response in responses)
        {
            using (response)
            {
                Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
                var result = await response.Content.ReadFromJsonAsync<JsonElement>();
                Assert.Equal("communications_disabled", result.GetProperty("code").GetString());
                Assert.False(result.TryGetProperty("messageId", out _));
                Assert.False(result.TryGetProperty("sentAt", out _));
            }
        }
        factory.Repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Communication_status_is_explicit_and_non_admins_cannot_request_test_sends()
    {
        using var factory = new ControllerFactory();
        using var client = factory.Client();
        // The summary reads the database (no fallback zeros); its explicit status is checked in MessageTemplateTests.
        client.DefaultRequestHeaders.Remove("X-Test-Role");
        client.DefaultRequestHeaders.Add("X-Test-Role", "Reception");
        using var response = await Send(
            client,
            "/api/communications/send-test",
            new
            {
                channel = "sms",
                recipient = "+351900000000",
                message = "Blocked",
            }
        );
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        factory.Repository.VerifyNoOtherCalls();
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
                r.ServicesPageAsync(factory.ClinicId, "Consulta", 2, 10, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(new PagedResult<Service>([item], 2, 10, 11));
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
                    new(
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
            request.Headers.Add("Idempotency-Key", key);
        return await client.SendAsync(request);
    }

    private sealed class ControllerFactory(string? trustedProxy = null) : WebApplicationFactory<Program>
    {
        public Guid ClinicId { get; } = Guid.NewGuid();
        public Mock<IClinicRepository> Repository { get; } = new(MockBehavior.Strict);

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Tenancy:Enabled", "false");
            builder.UseSetting("Setup:InitializeOnStart", "false");
            builder.UseSetting("Clinic:Id", ClinicId.ToString());
            builder.UseSetting("ConnectionStrings:Clinic", "Host=localhost;Database=unused;Username=unused");
            if (trustedProxy is not null)
                builder.UseSetting("Proxy:KnownProxies:0", trustedProxy);
            builder.UseSetting(
                "DataProtection:Path",
                Path.Combine(Path.GetTempPath(), "gabineteflow-test-keys")
            );
            builder.ConfigureTestServices(services =>
            {
                services.Configure<HttpsRedirectionOptions>(options => options.HttpsPort = 443);
                services.RemoveAll<IClinicRepository>();
                services.AddSingleton(Repository.Object);
                var ownership = new Mock<GabineteFlow.Api.Tenancy.ILegacyClinicOrganizationResolver>();
                ownership
                    .Setup(x => x.ResolveAsync(ClinicId, It.IsAny<CancellationToken>()))
                    .ReturnsAsync(ClinicId);
                services.RemoveAll<GabineteFlow.Api.Tenancy.ILegacyClinicOrganizationResolver>();
                services.AddSingleton(ownership.Object);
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
                new() { BaseAddress = new("https://localhost"), AllowAutoRedirect = false }
            );
            client.DefaultRequestHeaders.Add("X-Test-Role", "Admin");
            return client;
        }
    }

    private sealed record TestClinic(Guid Id);

    private sealed class TestAuthentication(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        TestClinic clinic
    ) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var identity = new ClaimsIdentity(
                new[]
                {
                    new Claim(ClaimTypes.NameIdentifier, "actor"),
                    new Claim(ClaimTypes.Name, "Test"),
                    new Claim(ClaimTypes.Role, Request.Headers["X-Test-Role"].ToString()),
                    new Claim("clinic_id", clinic.Id.ToString()),
                },
                Scheme.Name
            );
            return Task.FromResult(
                AuthenticateResult.Success(new(new ClaimsPrincipal(identity), Scheme.Name))
            );
        }
    }
}
