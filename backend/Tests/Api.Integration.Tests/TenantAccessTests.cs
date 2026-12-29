using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Commercial;
using GabineteFlow.Domain.Enums;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;

namespace GabineteFlow.Api.Integration.Tests;

// Real HTTP pipeline, with an in-process entitlement double: no administrative DB or XD calls.
public sealed class TenantAccessTests
{
    [Fact]
    public async Task Subscription_denial_preserves_distinct_reason_in_http_response()
    {
        using var host = new TenantFactory();
        host.Resolve(
            new EstablishmentAccessResult(
                EstablishmentAccessStatus.SubscriptionRestricted,
                Reason: "SubscriptionExpired"
            )
        );
        using var client = host.Client();
        using var response = await client.GetAsync("/api/patients");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("SubscriptionRestricted", problem.GetProperty("code").GetString());
        Assert.Equal("SubscriptionExpired", problem.GetProperty("reason").GetString());
        host.Application.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("11111111-1111-1111-1111-111111111111,22222222-2222-2222-2222-222222222222")]
    public async Task Invalid_selection_is_rejected_before_querying_rights(string header)
    {
        using var host = new TenantFactory();
        using var client = host.Client(header);
        using var response = await client.GetAsync("/api/patients");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        host.Entitlements.VerifyNoOtherCalls();
        host.Application.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(EstablishmentAccessStatus.SelectionRequired, 400)]
    [InlineData(EstablishmentAccessStatus.Forbidden, 403)]
    [InlineData(EstablishmentAccessStatus.SubscriptionRestricted, 403)]
    public async Task Non_authorized_resolution_never_reaches_business_logic(
        EstablishmentAccessStatus status,
        int code
    )
    {
        using var host = new TenantFactory();
        host.Resolve(new EstablishmentAccessResult(status));
        using var client = host.Client();
        using var response = await client.GetAsync("/api/patients");
        Assert.Equal(code, (int)response.StatusCode);
        host.Application.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Requested_foreign_establishment_is_not_replaced_by_a_permitted_one()
    {
        using var host = new TenantFactory();
        host.Resolve(host.Authorized());
        using var client = host.Client(Guid.NewGuid().ToString());
        using var response = await client.GetAsync("/api/patients");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        host.Application.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Provider_failure_and_missing_provider_fail_closed()
    {
        using var host = new TenantFactory();
        host.Entitlements.Setup(x => x.ResolveContextAsync("actor", null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("private-provider-detail"));
        using var client = host.Client();
        using var response = await client.GetAsync("/api/patients");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.DoesNotContain("private-provider-detail", await response.Content.ReadAsStringAsync());
        host.Application.VerifyNoOtherCalls();

        using var unconfigured = new TenantFactory(false);
        using var otherClient = unconfigured.Client();
        using var unavailable = await otherClient.GetAsync("/api/patients");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
    }

    [Fact]
    public async Task Selected_establishment_is_passed_to_business_logic_and_revocation_is_immediate()
    {
        using var host = new TenantFactory();
        host.Resolve(host.Authorized());
        host.Application.Setup(x =>
                x.SearchPatientsAsync(host.EstablishmentId, null, null, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(Array.Empty<PatientView>());
        using var client = host.Client(host.EstablishmentId.ToString());
        using var allowed = await client.GetAsync("/api/patients");
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        host.Resolve(new EstablishmentAccessResult(EstablishmentAccessStatus.Forbidden));
        using var revoked = await client.GetAsync("/api/patients");
        Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);
        host.Application.Verify(
            x => x.SearchPatientsAsync(host.EstablishmentId, null, null, It.IsAny<CancellationToken>()),
            Times.Once
        );
    }

    [Fact]
    public async Task Current_scoped_role_overrides_old_admin_cookie_role()
    {
        using var host = new TenantFactory();
        host.Resolve(host.Authorized("Reception"));
        using var client = host.Client();
        using var response = await client.GetAsync("/api/services/page");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        host.Application.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Suspended_or_unlicensed_appointment_create_is_blocked(bool suspended)
    {
        using var host = new TenantFactory();
        host.Resolve(
            suspended
                ? new EstablishmentAccessResult(EstablishmentAccessStatus.SubscriptionRestricted)
                : host.Authorized(modules: [])
        );
        using var client = host.Client();
        using var response = await client.PostAsJsonAsync("/api/appointments", new { });
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(
            suspended ? "SubscriptionRestricted" : "ModuleNotLicensed",
            error.GetProperty("code").GetString()
        );
        host.Application.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Authorized_mutation_still_requires_csrf()
    {
        using var host = new TenantFactory();
        host.Resolve(host.Authorized());
        using var client = host.Client();
        using var response = await client.PostAsJsonAsync("/api/appointments", new { });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        host.Application.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Auth_recovery_does_not_require_tenant_and_xd_is_not_process_wide()
    {
        using var host = new TenantFactory();
        using var client = host.Client();
        using var csrf = await client.GetAsync("/api/auth/csrf");
        Assert.Equal(HttpStatusCode.OK, csrf.StatusCode);
        host.Entitlements.VerifyNoOtherCalls();
        using var scope = host.Services.CreateScope();
        var xd = scope.ServiceProvider.GetRequiredService<IXdIntegrationService>();
        Assert.False(xd.Capabilities.Configured);
        Assert.False(xd.Capabilities.CustomerRead);
        Assert.False(xd.Capabilities.CustomerWrite);
    }

    [Fact]
    public async Task Reactivation_allows_schedule_with_selected_context_and_valid_csrf()
    {
        using var host = new TenantFactory();
        using var client = host.Client(host.EstablishmentId.ToString());
        host.Resolve(new EstablishmentAccessResult(EstablishmentAccessStatus.SubscriptionRestricted));
        using var suspended = await client.PostAsJsonAsync("/api/appointments", new { });
        Assert.Equal(HttpStatusCode.Forbidden, suspended.StatusCode);

        host.Resolve(host.Authorized());
        var request = new ScheduleAppointment(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            "2026-11-01T10:00:00Z"
        );
        var view = new AppointmentView(
            Guid.NewGuid(),
            request.PatientId,
            "Test",
            request.ServiceId,
            "Test",
            request.PractitionerId,
            "Test",
            DateTimeOffset.Parse(request.StartsAt),
            DateTimeOffset.Parse(request.StartsAt).AddMinutes(30),
            20,
            AppointmentStatus.Scheduled,
            1,
            null
        );
        host.Application.Setup(x =>
                x.ScheduleAsync(
                    new ClinicContext(host.EstablishmentId, "actor"),
                    request,
                    "test-key",
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new CreatedAppointment(view, false));
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        using var message = new HttpRequestMessage(HttpMethod.Post, "/api/appointments")
        {
            Content = JsonContent.Create(request),
        };
        message.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        message.Headers.Add("Idempotency-Key", "test-key");
        using var created = await client.SendAsync(message);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(
            view.Id,
            (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid()
        );
        host.Application.VerifyAll();
    }

    [Fact]
    public async Task Revoking_xd_sync_makes_appointment_enrichment_not_available()
    {
        using var host = new TenantFactory();
        using var client = host.Client();
        var licensed = host.Authorized(modules: [ModuleCatalog.Core, ModuleCatalog.XdSync]);
        var start = DateTimeOffset.UnixEpoch;
        var appointment = new AppointmentView(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "Paciente de teste",
            Guid.NewGuid(),
            "Consulta",
            Guid.NewGuid(),
            "Profissional de teste",
            start,
            start.AddMinutes(30),
            20,
            AppointmentStatus.Scheduled,
            1,
            null
        );
        var customer = new XdCustomer(7, "C7", "Paciente XD", null, null, null, false);
        host.Application.Setup(x =>
                x.GetAppointmentAsync(
                    host.EstablishmentId,
                    appointment.Id,
                    It.IsAny<bool>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                (Guid clinic, Guid id, bool enrich, CancellationToken ct) =>
                    new AppointmentDetails(
                        appointment,
                        enrich
                            ? new XdEnrichment("Available", customer, start)
                            : new XdEnrichment("NotRequested", null, start)
                    )
            );
        var route = $"/api/appointments/{appointment.Id}?enrichXd=true";

        host.Resolve(licensed);
        var before = await client.GetFromJsonAsync<JsonElement>(route);
        Assert.Equal("Available", before.GetProperty("xd").GetProperty("status").GetString());
        Assert.Equal(
            customer.Id,
            before.GetProperty("xd").GetProperty("customer").GetProperty("id").GetInt32()
        );

        host.Resolve(
            licensed with
            {
                Context = licensed.Context! with
                {
                    ActiveModules = new HashSet<string> { ModuleCatalog.Core },
                },
            }
        );
        var after = await client.GetFromJsonAsync<JsonElement>(route);
        Assert.Equal(appointment.Id, after.GetProperty("appointment").GetProperty("id").GetGuid());
        var xd = after.GetProperty("xd");
        Assert.Equal("NotAvailable", xd.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, xd.GetProperty("customer").ValueKind);
    }

    [Theory]
    [InlineData(true, HttpStatusCode.Created)]
    [InlineData(false, HttpStatusCode.NoContent)]
    public async Task Revoking_xd_sync_blocks_patient_import_and_link(
        bool import,
        HttpStatusCode licensedStatus
    )
    {
        using var host = new TenantFactory();
        using var client = host.Client();
        var licensed = host.Authorized(modules: [ModuleCatalog.Core, ModuleCatalog.XdSync]);
        var context = new ClinicContext(host.EstablishmentId, "actor");
        var patientId = Guid.NewGuid();
        const int customerId = 7;
        host.Application.Setup(x => x.ImportPatientAsync(context, customerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new PatientView(
                    patientId,
                    licensed.Context!.OrganizationId,
                    "Paciente de teste",
                    null,
                    null,
                    null,
                    true,
                    DateTimeOffset.UnixEpoch
                )
            );
        host.Application.Setup(x =>
                x.LinkPatientAsync(context, patientId, customerId, It.IsAny<CancellationToken>())
            )
            .Returns(Task.CompletedTask);
        var route = import ? "/api/patients/import-from-xd" : $"/api/patients/{patientId}/xd-reference";

        async Task<HttpResponseMessage> Send()
        {
            var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
            using var request = new HttpRequestMessage(import ? HttpMethod.Post : HttpMethod.Put, route)
            {
                Content = JsonContent.Create(new XdCustomerRequest(customerId)),
            };
            request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
            return await client.SendAsync(request);
        }

        host.Resolve(licensed);
        using var before = await Send();
        Assert.Equal(licensedStatus, before.StatusCode);

        host.Resolve(
            licensed with
            {
                Context = licensed.Context! with
                {
                    ActiveModules = new HashSet<string> { ModuleCatalog.Core },
                },
            }
        );
        using var after = await Send();
        Assert.Equal(HttpStatusCode.Forbidden, after.StatusCode);
        var error = await after.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("ModuleNotLicensed", error.GetProperty("code").GetString());
        Assert.Equal(ModuleCatalog.XdSync, error.GetProperty("module").GetString());
    }

    [Fact]
    public async Task Switching_establishments_does_not_reuse_previous_request_context()
    {
        using var host = new TenantFactory();
        var second = Guid.NewGuid();
        host.Entitlements.Setup(x =>
                x.ResolveContextAsync("actor", host.EstablishmentId, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(host.Authorized());
        host.Entitlements.Setup(x => x.ResolveContextAsync("actor", second, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new EstablishmentAccessResult(
                    EstablishmentAccessStatus.Authorized,
                    new EstablishmentExecutionContext(
                        Guid.NewGuid(),
                        second,
                        "actor",
                        "Reception",
                        new HashSet<string> { "Core" }
                    )
                )
            );
        foreach (var establishment in new[] { host.EstablishmentId, second })
        {
            host.Application.Setup(x =>
                    x.SearchPatientsAsync(establishment, null, null, It.IsAny<CancellationToken>())
                )
                .ReturnsAsync(Array.Empty<PatientView>());
        }

        using var client = host.Client();
        foreach (var establishment in new[] { host.EstablishmentId, second })
        {
            client.DefaultRequestHeaders.Remove("X-Establishment-Id");
            client.DefaultRequestHeaders.Add("X-Establishment-Id", establishment.ToString());
            using var response = await client.GetAsync("/api/patients");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            host.Application.Verify(
                x => x.SearchPatientsAsync(establishment, null, null, It.IsAny<CancellationToken>()),
                Times.Once
            );
        }
    }

    [Fact]
    public async Task Resolution_for_another_user_is_rejected()
    {
        using var host = new TenantFactory();
        var allowed = host.Authorized();
        host.Resolve(allowed with { Context = allowed.Context! with { UserId = "another-user" } });
        using var client = host.Client();
        using var response = await client.GetAsync("/api/patients");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        host.Application.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Directory_uses_authenticated_user_without_needing_a_selected_or_licensed_context()
    {
        using var host = new TenantFactory();
        host.Directory.Setup(x => x.ListAsync("actor", It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new[] { new EstablishmentChoice(host.EstablishmentId, Guid.NewGuid(), "Org A", "Unidade A") }
            );
        using var client = host.Client(Guid.NewGuid().ToString());
        using var response = await client.GetAsync("/api/auth/establishments");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            host.EstablishmentId,
            Assert.Single((await response.Content.ReadFromJsonAsync<EstablishmentChoice[]>())!).Id
        );
        host.Entitlements.VerifyNoOtherCalls();
        host.Application.VerifyNoOtherCalls();
        host.Directory.VerifyAll();
    }

    [Fact]
    public async Task Administrative_provider_controls_http_access_after_suspension_module_change_and_revocation()
    {
        using var host = new TenantFactory();
        var now = DateTimeOffset.UtcNow;
        var org = new Organization(Guid.NewGuid(), "Org A", null, null, now);
        var establishment = new Establishment(
            host.EstablishmentId,
            org.Id,
            "Unidade A",
            "Europe/Lisbon",
            now
        );
        var subscription = new Subscription(
            Guid.NewGuid(),
            org.Id,
            SubscriptionStatus.Active,
            now.AddDays(-1),
            now.AddDays(30)
        );
        var module = new SubscriptionModule(
            Guid.NewGuid(),
            subscription.Id,
            "Core",
            ModuleScope.Organization,
            null,
            now
        );
        var access = new EstablishmentAccess(
            Guid.NewGuid(),
            org.Id,
            establishment.Id,
            "actor",
            EstablishmentRole.Reception,
            now
        );
        var repository = new Mock<IAdminRepository>(MockBehavior.Strict);
        repository
            .Setup(x => x.ListAuthorizationOrganizationsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new[] { new Admin.Core.Dtos.AuthorizationOrganization(org.Id, org.Status) });
        repository
            .Setup(x => x.ListAuthorizedEstablishmentsAsync("actor", org.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
                access.Active && establishment.Active
                    ? new[]
                    {
                        new Admin.Core.Dtos.AuthorizedEstablishment(establishment.Id, access.Role, false),
                    }
                    : []
            );
        repository
            .Setup(x => x.GetAuthorizationSubscriptionAsync(org.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
                new Admin.Core.Dtos.AuthorizationSubscription(
                    subscription.Id,
                    subscription.Status,
                    subscription.StartsAt,
                    subscription.CurrentPeriodEnd,
                    subscription.GracePeriodDays
                )
            );
        repository
            .Setup(x => x.ListAuthorizationModulesAsync(subscription.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => module.Active ? new[] { module.ModuleCode } : []);
        host.Application.Setup(x =>
                x.SearchPatientsAsync(establishment.Id, null, null, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(Array.Empty<PatientView>());
        using var configured = host.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IEstablishmentAccessService>();
                services.AddScoped<IEstablishmentAccessService>(_ => new EstablishmentAccessService(
                    repository.Object,
                    TimeProvider.System
                ));
            })
        );
        using var client = configured.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        client.DefaultRequestHeaders.Add("X-Establishment-Id", establishment.Id.ToString());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/patients")).StatusCode);
        subscription.Suspend("Teste", now);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/patients")).StatusCode);
        subscription.Reactivate();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/patients")).StatusCode);
        module.Deactivate();
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/patients")).StatusCode);
        module.Activate();
        access.Revoke();
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/patients")).StatusCode);
        client.DefaultRequestHeaders.Remove("X-Establishment-Id");
        client.DefaultRequestHeaders.Add("X-Establishment-Id", Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/patients")).StatusCode);
        host.Application.Verify(
            x => x.SearchPatientsAsync(establishment.Id, null, null, It.IsAny<CancellationToken>()),
            Times.Exactly(2)
        );
    }

    private sealed class TenantFactory(bool registerProvider = true) : WebApplicationFactory<Program>
    {
        public Guid EstablishmentId { get; } = Guid.NewGuid();
        public Mock<IEstablishmentAccessService> Entitlements { get; } = new(MockBehavior.Strict);
        public Mock<IClinicApplicationService> Application { get; } = new(MockBehavior.Strict);
        public Mock<IEstablishmentDirectory> Directory { get; } = new(MockBehavior.Strict);

        public EstablishmentAccessResult Authorized(string role = "Admin", string[]? modules = null)
        {
            return new EstablishmentAccessResult(
                EstablishmentAccessStatus.Authorized,
                new EstablishmentExecutionContext(
                    Guid.NewGuid(),
                    EstablishmentId,
                    "actor",
                    role,
                    new HashSet<string>(modules ?? ["Core"])
                )
            );
        }

        public void Resolve(EstablishmentAccessResult result)
        {
            Entitlements
                .Setup(x => x.ResolveContextAsync("actor", It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(result);
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Clinic:Id", "");
            builder.UseSetting("ConnectionStrings:Clinic", "Host=localhost;Database=unused;Username=unused");
            builder.UseSetting(
                "DataProtection:Path",
                Path.Combine(Path.GetTempPath(), "gabineteflow-test-keys")
            );
            builder.ConfigureTestServices(services =>
            {
                if (registerProvider)
                {
                    services.RemoveAll<IEstablishmentAccessService>();
                    services.AddSingleton(Entitlements.Object);
                }

                services.RemoveAll<IClinicApplicationService>();
                services.AddSingleton(Application.Object);
                services.RemoveAll<IWorkspaceCatalogApplicationService>();
                services.AddSingleton<IWorkspaceCatalogApplicationService>(Application.Object);
                services.RemoveAll<IPatientApplicationService>();
                services.AddSingleton<IPatientApplicationService>(Application.Object);
                services.RemoveAll<IXdCustomerApplicationService>();
                services.AddSingleton<IXdCustomerApplicationService>(Application.Object);
                services.RemoveAll<IAppointmentApplicationService>();
                services.AddSingleton<IAppointmentApplicationService>(Application.Object);
                services.RemoveAll<ICashRegisterApplicationService>();
                services.AddSingleton<ICashRegisterApplicationService>(Application.Object);
                services.RemoveAll<IClinicalRecordsApplicationService>();
                services.AddSingleton<IClinicalRecordsApplicationService>(Application.Object);
                services.RemoveAll<IReportsApplicationService>();
                services.AddSingleton<IReportsApplicationService>(Application.Object);
                services.RemoveAll<IEstablishmentDirectory>();
                services.AddSingleton(Directory.Object);
                services
                    .AddAuthentication(o =>
                    {
                        o.DefaultAuthenticateScheme = "TenantTest";
                        o.DefaultChallengeScheme = "TenantTest";
                        o.DefaultForbidScheme = "TenantTest";
                    })
                    .AddScheme<AuthenticationSchemeOptions, TestAuthentication>("TenantTest", _ => { });
            });
        }

        public HttpClient Client(string? establishment = null)
        {
            var client = CreateClient(
                new WebApplicationFactoryClientOptions
                {
                    BaseAddress = new Uri("https://localhost"),
                    AllowAutoRedirect = false,
                }
            );
            if (establishment is not null)
            {
                client.DefaultRequestHeaders.Add("X-Establishment-Id", establishment);
            }

            return client;
        }
    }

    private sealed class TestAuthentication(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder
    ) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            return Task.FromResult(
                AuthenticateResult.Success(
                    new AuthenticationTicket(
                        new ClaimsPrincipal(
                            new ClaimsIdentity(
                                [
                                    new Claim(ClaimTypes.NameIdentifier, "actor"),
                                    new Claim(ClaimTypes.Role, "Admin"),
                                    new Claim("clinic_id", Guid.NewGuid().ToString()),
                                ],
                                Scheme.Name
                            )
                        ),
                        Scheme.Name
                    )
                )
            );
        }
    }
}
