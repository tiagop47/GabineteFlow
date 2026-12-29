using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using GabineteFlow.Api.PatientPortal;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class OnlineBookingProposalHttpTests
{
    private static readonly DateTimeOffset ProposedStart = new(2030, 5, 2, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ProposedEnd = ProposedStart.AddMinutes(30);
    private static readonly DateTimeOffset ExpiresAt = ProposedStart.AddHours(-2);

    private static readonly JsonSerializerOptions ApiJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    [Fact]
    public async Task Staff_propose_enforces_precondition_csrf_role_and_returns_etag_no_store()
    {
        var booking = new Mock<IOnlineBookingRepository>();
        var modules = new Mock<IOrganizationModules>();
        var appointmentId = Guid.NewGuid();
        var patientId = Guid.NewGuid();

        using var root = new ControllerTests.ControllerFactory();
        modules
            .Setup(x =>
                x.HasModuleAsync(It.IsAny<Guid>(), OnlineBookingModule.Code, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(true);

        var proposedView = new PendingOnlineRequest(
            appointmentId,
            2,
            ProposedStart.AddDays(-1),
            ProposedStart.AddDays(-1).AddMinutes(30),
            patientId,
            "Pessoa Fictícia",
            "918000011",
            "pessoa@example.invalid",
            "Consulta",
            "Ana",
            [],
            true,
            AppointmentProposalStatus.Proposed,
            1,
            ProposedStart,
            ProposedEnd,
            ExpiresAt
        );

        booking
            .Setup(x =>
                x.ProposeAsync(
                    It.Is<ClinicContext>(c => c.ClinicId == root.ClinicId),
                    appointmentId,
                    1,
                    ProposedStart,
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(proposedView);
        booking
            .Setup(x =>
                x.ProposeAsync(
                    It.Is<ClinicContext>(c => c.ClinicId == root.ClinicId),
                    appointmentId,
                    99,
                    ProposedStart,
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new StaleVersionException());
        booking
            .Setup(x =>
                x.ProposeAsync(
                    It.Is<ClinicContext>(c => c.ClinicId == root.ClinicId),
                    appointmentId,
                    2,
                    ProposedStart,
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new ConflictException("Apenas pedidos associados à Área de cliente."));

        var rights = new Mock<IEstablishmentAccessService>();
        rights
            .Setup(x => x.ResolveContextAsync("actor", It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new EstablishmentAccessResult(
                    EstablishmentAccessStatus.Authorized,
                    new EstablishmentExecutionContext(
                        root.ClinicId,
                        root.ClinicId,
                        "actor",
                        "Admin",
                        new HashSet<string> { "Core", OnlineBookingModule.Code }
                    )
                )
            );

        using var factory = root.WithWebHostBuilder(b =>
            b.ConfigureTestServices(services =>
            {
                services.RemoveAll<IOnlineBookingRepository>();
                services.AddSingleton(booking.Object);
                services.RemoveAll<IOrganizationModules>();
                services.AddSingleton(modules.Object);
                services.RemoveAll<IEstablishmentAccessService>();
                services.AddSingleton(rights.Object);
            })
        );
        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        client.DefaultRequestHeaders.Add("X-Test-Role", "Admin");
        var csrf = (await client.GetFromJsonAsync<CsrfTokenView>("/api/auth/csrf"))!.Token;

        // Missing If-Match -> 428
        using (
            var req = PostPropose(appointmentId, csrf, null, new { startsAt = ProposedStart.ToString("O") })
        )
        using (var res = await client.SendAsync(req))
        {
            Assert.Equal(HttpStatusCode.PreconditionRequired, res.StatusCode);
        }

        // Unknown / free-message field -> 400
        using (
            var req = PostPropose(
                appointmentId,
                csrf,
                "\"1\"",
                new { startsAt = ProposedStart.ToString("O"), message = "texto livre" }
            )
        )
        using (var res = await client.SendAsync(req))
        {
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // Missing CSRF -> 400
        using (
            var req = PostPropose(
                appointmentId,
                null,
                "\"1\"",
                new { startsAt = ProposedStart.ToString("O") }
            )
        )
        using (var res = await client.SendAsync(req))
        {
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // Valid propose -> 200 + ETag + no-store + flat proposal fields
        using (
            var req = PostPropose(
                appointmentId,
                csrf,
                "\"1\"",
                new { startsAt = ProposedStart.ToString("O") }
            )
        )
        using (var res = await client.SendAsync(req))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            Assert.True(res.Headers.CacheControl?.NoStore);
            Assert.Equal("\"2\"", res.Headers.ETag?.Tag);
            var body = await res.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(body.GetProperty("canProposeInPortal").GetBoolean());
            Assert.Equal("Proposed", body.GetProperty("proposalStatus").GetString());
            Assert.Equal(1, body.GetProperty("proposalVersion").GetInt32());
            Assert.Equal(ProposedStart, body.GetProperty("proposedStartsAt").GetDateTimeOffset());
            Assert.Equal(ProposedEnd, body.GetProperty("proposedEndsAt").GetDateTimeOffset());
            Assert.Equal(ExpiresAt, body.GetProperty("proposalExpiresAt").GetDateTimeOffset());
            Assert.False(body.TryGetProperty("portalRequestOwnerId", out _));
        }

        // Stale version -> 412
        using (
            var req = PostPropose(
                appointmentId,
                csrf,
                "\"99\"",
                new { startsAt = ProposedStart.ToString("O") }
            )
        )
        using (var res = await client.SendAsync(req))
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, res.StatusCode);
        }

        // Conflict (anonymous/closed/unavailable) -> 409
        using (
            var req = PostPropose(
                appointmentId,
                csrf,
                "\"2\"",
                new { startsAt = ProposedStart.ToString("O") }
            )
        )
        using (var res = await client.SendAsync(req))
        {
            Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        }

        // Practitioner role denied -> 403 (EmployeeAccessFilter default deny)
        var practitionerRights = new Mock<IEstablishmentAccessService>();
        practitionerRights
            .Setup(x => x.ResolveContextAsync("actor", It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new EstablishmentAccessResult(
                    EstablishmentAccessStatus.Authorized,
                    new EstablishmentExecutionContext(
                        root.ClinicId,
                        root.ClinicId,
                        "actor",
                        "Practitioner",
                        new HashSet<string> { "Core", OnlineBookingModule.Code }
                    )
                )
            );
        using var practitionerFactory = root.WithWebHostBuilder(b =>
            b.ConfigureTestServices(services =>
            {
                services.RemoveAll<IOnlineBookingRepository>();
                services.AddSingleton(booking.Object);
                services.RemoveAll<IEstablishmentAccessService>();
                services.AddSingleton(practitionerRights.Object);
            })
        );
        using var practitionerClient = practitionerFactory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        practitionerClient.DefaultRequestHeaders.Add("X-Test-Role", "Practitioner");
        var practitionerCsrf = (
            await practitionerClient.GetFromJsonAsync<CsrfTokenView>("/api/auth/csrf")
        )!.Token;
        using (
            var req = PostPropose(
                appointmentId,
                practitionerCsrf,
                "\"1\"",
                new { startsAt = ProposedStart.ToString("O") }
            )
        )
        using (var res = await practitionerClient.SendAsync(req))
        {
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        }

        using (
            var res = await practitionerClient.GetAsync(
                $"/api/online-booking/requests/{appointmentId}/proposal-slots?date=2030-05-02"
            )
        )
        {
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        }
    }

    [Fact]
    public async Task Portal_accept_requires_active_booking_while_decline_allows_paused_public_page_and_rate_limits()
    {
        using var root = new ControllerTests.ControllerFactory();
        var booking = new Mock<IOnlineBookingRepository>();
        var modules = new Mock<IOrganizationModules>();
        var identity = new Mock<IPatientPortalIdentity>();
        var target = new PublicBookingTarget(root.ClinicId, root.ClinicId);
        var appointmentId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();
        var practitionerId = Guid.NewGuid();

        modules
            .Setup(x =>
                x.HasModuleAsync(
                    target.OrganizationId,
                    OnlineBookingModule.Code,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(true);

        // "gabinete" has booking enabled; "pausado" has homepage published but booking paused.
        booking
            .Setup(x => x.FindEnabledBySlugAsync("gabinete", It.IsAny<CancellationToken>()))
            .ReturnsAsync(target);
        booking
            .Setup(x => x.FindPublicAccessBySlugAsync("gabinete", It.IsAny<CancellationToken>()))
            .ReturnsAsync(target);
        booking
            .Setup(x => x.FindEnabledBySlugAsync("pausado", It.IsAny<CancellationToken>()))
            .ReturnsAsync((PublicBookingTarget?)null);
        booking
            .Setup(x => x.FindPublicAccessBySlugAsync("pausado", It.IsAny<CancellationToken>()))
            .ReturnsAsync(target);

        var acceptedDto = new PortalBookingRequest(
            appointmentId,
            ProposedStart,
            "Consulta",
            "Ana",
            PortalBookingStatus.Accepted,
            ProposedEnd,
            serviceId,
            practitionerId,
            AppointmentProposalStatus.Accepted,
            1,
            ProposedStart,
            ProposedEnd,
            ExpiresAt
        );
        var declinedDto = acceptedDto with
        {
            Status = PortalBookingStatus.Cancelled,
            ProposalStatus = AppointmentProposalStatus.Declined,
        };

        booking
            .Setup(x =>
                x.AcceptProposalAsync(
                    target,
                    "portal-user",
                    appointmentId,
                    1,
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<Func<CancellationToken, Task<bool>>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(acceptedDto);
        booking
            .Setup(x =>
                x.DeclineProposalAsync(
                    target,
                    "portal-user",
                    appointmentId,
                    1,
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<Func<CancellationToken, Task<bool>>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(declinedDto);
        identity.Setup(x => x.IsCurrentAsync(root.ClinicId, "portal-user", "stamp")).ReturnsAsync(true);
        identity
            .Setup(x => x.RedeemLinkAsync(root.ClinicId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PatientPortalCredential("portal-user", "stamp"));

        using var factory = root.WithWebHostBuilder(b =>
            b.ConfigureTestServices(services =>
            {
                services.AddSingleton(booking.Object);
                services.AddSingleton(modules.Object);
                services.AddSingleton(identity.Object);
                services.PostConfigure<AuthenticationOptions>(o =>
                {
                    o.DefaultAuthenticateScheme = IdentityConstants.ApplicationScheme;
                    o.DefaultChallengeScheme = IdentityConstants.ApplicationScheme;
                });
            })
        );
        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );

        var anonCsrf = (await client.GetFromJsonAsync<CsrfTokenView>("/api/auth/csrf"))!.Token;

        // Unauthenticated accept/decline -> 401
        using (
            var req = PostPortal(
                $"/api/patient-portal/session/gabinete/requests/{appointmentId}/proposal/accept",
                anonCsrf,
                new { proposalVersion = 1 }
            )
        )
        using (var res = await client.SendAsync(req))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        }

        // Redeem portal session
        var token = new string('a', 43);
        using (var req = PostPortal("/api/patient-portal/session/gabinete/redeem", anonCsrf, new { token }))
        using (var res = await client.SendAsync(req))
        {
            Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        }

        var portalCsrf = (
            await client.GetFromJsonAsync<CsrfTokenView>("/api/patient-portal/session/gabinete")
        )!.Token;

        // Accept on active booking slug -> 200
        using (
            var req = PostPortal(
                $"/api/patient-portal/session/gabinete/requests/{appointmentId}/proposal/accept",
                portalCsrf,
                new { proposalVersion = 1 }
            )
        )
        using (var res = await client.SendAsync(req))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            Assert.True(res.Headers.CacheControl?.NoStore);
            var body = await res.Content.ReadFromJsonAsync<PortalBookingRequest>(ApiJson);
            Assert.Equal(acceptedDto, body);
        }

        // Accept on paused booking slug -> 404 (requires active booking policy)
        using (
            var req = PostPortal(
                $"/api/patient-portal/session/pausado/requests/{appointmentId}/proposal/accept",
                portalCsrf,
                new { proposalVersion = 1 }
            )
        )
        using (var res = await client.SendAsync(req))
        {
            Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        }

        // Decline on paused booking slug (homepage still published) -> 200
        using (
            var req = PostPortal(
                $"/api/patient-portal/session/pausado/requests/{appointmentId}/proposal/decline",
                portalCsrf,
                new { proposalVersion = 1 }
            )
        )
        using (var res = await client.SendAsync(req))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            var body = await res.Content.ReadFromJsonAsync<PortalBookingRequest>(ApiJson);
            Assert.Equal(declinedDto, body);
        }

        // Invalid version -> 400
        using (
            var req = PostPortal(
                $"/api/patient-portal/session/gabinete/requests/{appointmentId}/proposal/accept",
                portalCsrf,
                new { proposalVersion = 0 }
            )
        )
        using (var res = await client.SendAsync(req))
        {
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // Missing CSRF -> 400
        using (
            var req = PostPortal(
                $"/api/patient-portal/session/gabinete/requests/{appointmentId}/proposal/accept",
                null,
                new { proposalVersion = 1 }
            )
        )
        using (var res = await client.SendAsync(req))
        {
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // Rate limit enforced (patient-portal-redeem = 10/min; we already made 5 calls hitting that policy).
        var lastStatus = HttpStatusCode.OK;
        for (var i = 0; i < 8; i++)
        {
            using var req = PostPortal(
                $"/api/patient-portal/session/gabinete/requests/{appointmentId}/proposal/decline",
                portalCsrf,
                new { proposalVersion = 1 }
            );
            using var res = await client.SendAsync(req);
            lastStatus = res.StatusCode;
            if (lastStatus == HttpStatusCode.TooManyRequests)
            {
                break;
            }
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, lastStatus);
    }

    private static HttpRequestMessage PostPropose(
        Guid appointmentId,
        string? csrf,
        string? ifMatch,
        object body
    )
    {
        var req = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/online-booking/requests/{appointmentId}/propose"
        )
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        if (csrf is not null)
        {
            req.Headers.Add("X-CSRF-TOKEN", csrf);
        }

        if (ifMatch is not null)
        {
            req.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return req;
    }

    private static HttpRequestMessage PostPortal(string path, string? csrf, object body)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        if (csrf is not null)
        {
            req.Headers.Add("X-CSRF-TOKEN", csrf);
        }

        return req;
    }
}
