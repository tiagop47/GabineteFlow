using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Communications;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class PatientPortalSessionTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 0)]
    [InlineData(9, 4)]
    public void Portal_email_leaves_capacity_in_both_shared_daily_counters(int maximum, int ceiling)
    {
        var config = new ConfigurationManager();
        config["Communications:Limits:EmailsPerOrganizationPerDay"] = maximum.ToString();
        config["Communications:Limits:EmailsPlatformPerDay"] = "101";
        var portal = SendLimits.From(new PortalEmailBudget(config));
        Assert.Equal((ceiling, 50), portal.For("email"));
        Assert.Equal((maximum, 101), SendLimits.From(config).For("email"));
    }

    [Fact]
    public async Task Mail_adapter_preserves_recipient_restrictions_and_does_not_repeat_ambiguous_sends()
    {
        var gate = new Mock<IDeliveryGate>();
        gate.Setup(x => x.ChannelReady("email")).Returns(true);
        var safeguards = new Mock<ISendSafeguards>();
        var gateway = new Mock<IEmailGateway>();
        var organization = Guid.NewGuid();
        const string allowed = "pessoa@example.invalid";
        var link = new Uri("https://example.invalid/marcar/gabinete/conta#link=test");
        safeguards.Setup(x => x.RecipientAllowed("email", allowed)).Returns(true);
        safeguards
            .Setup(x => x.TryConsumeQuotaAsync(organization, It.IsAny<Guid>(), "email", 1, default))
            .ReturnsAsync(true);
        gateway
            .Setup(x => x.SendAsync(It.IsAny<EmailSubmission>(), default))
            .ReturnsAsync(new GatewayResult(DeliveryOutcome.Unknown));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection().Build();
        var delivery = new PatientPortalLinkDelivery(
            gate.Object,
            safeguards.Object,
            gateway.Object,
            configuration
        );
        Assert.False(await delivery.SendAsync(organization, allowed, link, default));
        // The Mailgun-era key must never silently authorize links on the Resend transport.
        configuration["PatientPortal:MailgunTrackingDisabled"] = "true";
        Assert.False(delivery.IsReady(organization));
        Assert.False(await delivery.SendAsync(organization, "outra@example.invalid", link, default));
        configuration["PatientPortal:EmailTrackingDisabled"] = "true";
        Assert.True(delivery.IsReady(organization));
        gateway.VerifyNoOtherCalls();
        Assert.True(await delivery.SendAsync(organization, allowed, link, default));
        gateway.Verify(
            x =>
                x.SendAsync(
                    It.Is<EmailSubmission>(m => m.Recipient == allowed && m.Text.Contains(link.AbsoluteUri)),
                    default
                ),
            Times.Once
        );
        gateway.VerifyNoOtherCalls();
        safeguards.Verify(x => x.ReleaseAsync(organization, It.IsAny<Guid>(), "email", default), Times.Never);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Patient_cookie_is_isolated_and_ends_on_logout_or_revocation(bool revoke)
    {
        using var root = new ControllerTests.ControllerFactory();
        var identity = new Mock<IPatientPortalIdentity>();
        const string email = "pessoa@example.invalid";
        const string slug = "gabinete";
        var tokenFromEmail = "";
        var used = false;
        var booking = new Mock<IOnlineBookingRepository>();
        var target = new PublicBookingTarget(root.ClinicId, root.ClinicId) { ClinicName = "Clínica Exemplo" };
        var requests = new PortalBookingRequests(
            "Europe/Lisbon",
            [
                new PortalBookingRequest(
                    Guid.NewGuid(),
                    DateTimeOffset.UtcNow,
                    "Avaliação",
                    "Ana",
                    PortalBookingStatus.Pending
                ),
            ],
            false
        );
        booking
            .Setup(x => x.FindEnabledBySlugAsync(slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync(target);
        booking
            .Setup(x => x.FindPublicAccessBySlugAsync(slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync(target);
        booking
            .Setup(x => x.FindEnabledBySlugAsync("outro", It.IsAny<CancellationToken>()))
            .ReturnsAsync(target with { ClinicId = Guid.NewGuid() });
        booking
            .Setup(x => x.FindPublicAccessBySlugAsync("outro", It.IsAny<CancellationToken>()))
            .ReturnsAsync(target with { ClinicId = Guid.NewGuid() });
        booking
            .Setup(x =>
                x.ListPortalRequestsAsync(
                    target,
                    "account",
                    1,
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(requests);
        var receipt = new OnlineBookingReceipt(
            "TESTE123",
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow.AddMinutes(30),
            "Avaliação",
            "Ana"
        );
        booking
            .Setup(x =>
                x.ExecuteRequestAsync(
                    target.ClinicId,
                    "portal-test",
                    It.IsAny<string>(),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<Func<Task<It.IsAnyType>>>(),
                    It.IsAny<Func<It.IsAnyType, Task<OnlineBookingReceipt>>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(receipt);
        var modules = new Mock<IOrganizationModules>();
        modules
            .Setup(x =>
                x.HasModuleAsync(root.ClinicId, OnlineBookingModule.Code, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(true);
        var delivery = new Mock<IPatientPortalLinkDelivery>();
        delivery.Setup(x => x.IsReady(It.IsAny<Guid>())).Returns(true);
        delivery
            .Setup(x =>
                x.SendAsync(
                    root.ClinicId,
                    email,
                    It.IsAny<Uri>(),
                    It.IsAny<CancellationToken>(),
                    It.IsAny<string?>()
                )
            )
            .Callback<Guid, string, Uri, CancellationToken, string?>(
                (_, _, link, _, clinicName) =>
                {
                    Assert.Equal(target.ClinicName, clinicName);
                    Assert.Equal(
                        "https://example.invalid/marcar/gabinete/conta",
                        link.GetLeftPart(UriPartial.Path)
                    );
                    Assert.Empty(link.Query);
                    tokenFromEmail = link.Fragment["#link=".Length..];
                }
            )
            .ReturnsAsync(true);
        identity
            .Setup(x =>
                x.IssueLinkAsync(root.ClinicId, email, It.IsAny<string>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(true);
        identity
            .Setup(x => x.RedeemLinkAsync(root.ClinicId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                (Guid clinicId, string token, CancellationToken ct) =>
                {
                    if (used || token != tokenFromEmail)
                    {
                        return null;
                    }

                    used = true;
                    return new PatientPortalCredential("account", "stamp");
                }
            );
        identity.Setup(x => x.IsCurrentAsync(root.ClinicId, "account", "stamp")).ReturnsAsync(true);
        using var factory = root.WithWebHostBuilder(builder =>
            builder
                .UseSetting("PatientPortal:PublicOrigin", "https://example.invalid")
                .ConfigureTestServices(services =>
                {
                    services.AddSingleton(identity.Object);
                    services.AddSingleton(booking.Object);
                    services.AddSingleton(modules.Object);
                    services.AddSingleton(delivery.Object);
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
        const string portal = "/api/patient-portal/session/gabinete";
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(portal)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(portal + "/requests")).StatusCode);
        var csrf = await client.GetFromJsonAsync<CsrfTokenView>("/api/auth/csrf");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", csrf!.Token);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await client.PostAsJsonAsync(portal + "/redeem", new { token = "invalid" })).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.Accepted,
            (await client.PostAsJsonAsync(portal + "/link", new { email })).StatusCode
        );
        Assert.Equal(43, tokenFromEmail.Length);
        var login = await client.PostAsJsonAsync(portal + "/redeem", new { token = tokenFromEmail });
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await client.PostAsJsonAsync(portal + "/redeem", new { token = tokenFromEmail })).StatusCode
        );
        var sessionView = await client.GetFromJsonAsync<PatientPortalSessionView>(portal);
        var token = Assert.IsType<string>(sessionView?.Token);
        Assert.Null(sessionView!.Contact?.Name);
        Assert.Null(sessionView.Contact?.Phone);
        using var own = await client.GetAsync(portal + "/requests?ownerId=outra-conta");
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        Assert.True(own.Headers.CacheControl?.NoStore);
        var result = await own.Content.ReadFromJsonAsync<JsonElement>();
        var item = Assert.Single(result.GetProperty("items").EnumerateArray());
        Assert.Equal(Assert.Single(requests.Items).Id, item.GetProperty("id").GetGuid());
        Assert.Equal("Pending", item.GetProperty("status").GetString());
        Assert.Equal(
            [
                "endsAt",
                "id",
                "practitionerId",
                "practitionerName",
                "preIntakeStatus",
                "proposalExpiresAt",
                "proposalStatus",
                "proposalVersion",
                "proposedEndsAt",
                "proposedStartsAt",
                "serviceId",
                "serviceName",
                "startsAt",
                "status",
            ],
            item.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray()
        );
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await client.GetAsync("/api/patient-portal/session/outro/requests")).StatusCode
        );
        booking.Verify(
            x =>
                x.ListPortalRequestsAsync(
                    It.IsAny<PublicBookingTarget>(),
                    It.IsAny<string>(),
                    It.IsAny<int>(),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await client.GetAsync("/api/auth/establishments")).StatusCode
        );
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/patients")).StatusCode);
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        using var forged = await Submit("");
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        using var created = await Submit(token);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(receipt, await created.Content.ReadFromJsonAsync<OnlineBookingReceipt>());
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await client.PostAsync("/api/patient-portal/session/logout", null)).StatusCode
        );
        if (revoke)
        {
            identity.Setup(x => x.IsCurrentAsync(root.ClinicId, "account", "stamp")).ReturnsAsync(false);
        }
        else
        {
            client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", token);
            Assert.Equal(
                HttpStatusCode.NoContent,
                (await client.PostAsync("/api/patient-portal/session/logout", null)).StatusCode
            );
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(portal)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(portal + "/requests")).StatusCode);

        async Task<HttpResponseMessage> Submit(string csrfToken)
        {
            using var message = new HttpRequestMessage(
                HttpMethod.Post,
                "/api/public/booking/gabinete/requests"
            )
            {
                Content = JsonContent.Create(
                    new OnlineBookingRequest(
                        Guid.NewGuid(),
                        null,
                        receipt.StartsAt.ToString("O"),
                        "Pessoa fictícia",
                        "918000041",
                        null,
                        true
                    )
                ),
            };
            message.Headers.Add("Idempotency-Key", "portal-test");
            if (csrfToken.Length > 0)
            {
                message.Headers.Add("X-CSRF-TOKEN", csrfToken);
            }

            return await client.SendAsync(message);
        }
    }

    [Fact]
    public async Task Link_appends_booking_resume_and_rejects_invalid_values()
    {
        using var root = new ControllerTests.ControllerFactory();
        var identity = new Mock<IPatientPortalIdentity>();
        var booking = new Mock<IOnlineBookingRepository>();
        var target = new PublicBookingTarget(root.ClinicId, root.ClinicId);
        booking
            .Setup(x => x.FindPublicAccessBySlugAsync("gabinete", It.IsAny<CancellationToken>()))
            .ReturnsAsync(target);
        var modules = new Mock<IOrganizationModules>();
        modules
            .Setup(x =>
                x.HasModuleAsync(root.ClinicId, OnlineBookingModule.Code, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(true);
        var delivery = new Mock<IPatientPortalLinkDelivery>();
        delivery.Setup(x => x.IsReady(It.IsAny<Guid>())).Returns(true);
        string? capturedFragment = null;
        delivery
            .Setup(x =>
                x.SendAsync(
                    root.ClinicId,
                    "pessoa@example.invalid",
                    It.IsAny<Uri>(),
                    It.IsAny<CancellationToken>(),
                    It.IsAny<string?>()
                )
            )
            .Callback<Guid, string, Uri, CancellationToken, string?>(
                (_, _, link, _, _) => capturedFragment = link.Fragment
            )
            .ReturnsAsync(true);
        identity
            .Setup(x =>
                x.IssueLinkAsync(
                    root.ClinicId,
                    "pessoa@example.invalid",
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(true);

        using var factory = root.WithWebHostBuilder(builder =>
            builder
                .UseSetting("PatientPortal:PublicOrigin", "https://example.invalid")
                .ConfigureTestServices(services =>
                {
                    services.AddSingleton(identity.Object);
                    services.AddSingleton(booking.Object);
                    services.AddSingleton(modules.Object);
                    services.AddSingleton(delivery.Object);
                })
        );
        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        var csrf = await client.GetFromJsonAsync<CsrfTokenView>("/api/auth/csrf");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", csrf!.Token);

        using var valid = await client.PostAsJsonAsync(
            "/api/patient-portal/session/gabinete/link",
            new { email = "pessoa@example.invalid", bookingResume = "eyJzIjoiMSJ9" }
        );
        Assert.Equal(HttpStatusCode.Accepted, valid.StatusCode);
        Assert.NotNull(capturedFragment);
        Assert.Contains("resume=eyJzIjoiMSJ9", capturedFragment!);

        using var tooLong = await client.PostAsJsonAsync(
            "/api/patient-portal/session/gabinete/link",
            new { email = "pessoa@example.invalid", bookingResume = new string('a', 321) }
        );
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);

        using var urlLike = await client.PostAsJsonAsync(
            "/api/patient-portal/session/gabinete/link",
            new { email = "pessoa@example.invalid", bookingResume = "https://" }
        );
        Assert.Equal(HttpStatusCode.BadRequest, urlLike.StatusCode);

        using var spaced = await client.PostAsJsonAsync(
            "/api/patient-portal/session/gabinete/link",
            new { email = "pessoa@example.invalid", bookingResume = "a b" }
        );
        Assert.Equal(HttpStatusCode.BadRequest, spaced.StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("short")]
    public async Task Request_link_returns_503_when_recipient_hash_key_is_missing_or_short(string hashKey)
    {
        using var root = new ControllerTests.ControllerFactory();
        var identity = new Mock<IPatientPortalIdentity>();
        var booking = new Mock<IOnlineBookingRepository>();
        var target = new PublicBookingTarget(root.ClinicId, root.ClinicId);
        booking
            .Setup(x => x.FindPublicAccessBySlugAsync("gabinete", It.IsAny<CancellationToken>()))
            .ReturnsAsync(target);
        var modules = new Mock<IOrganizationModules>();
        modules
            .Setup(x =>
                x.HasModuleAsync(root.ClinicId, OnlineBookingModule.Code, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(true);
        var delivery = new Mock<IPatientPortalLinkDelivery>();
        delivery.Setup(x => x.IsReady(It.IsAny<Guid>())).Returns(true);

        using var factory = root.WithWebHostBuilder(builder =>
            builder
                .UseSetting("PatientPortal:PublicOrigin", "https://example.invalid")
                .UseSetting("Communications:RecipientHashKey", hashKey)
                .ConfigureTestServices(services =>
                {
                    services.AddSingleton(identity.Object);
                    services.AddSingleton(booking.Object);
                    services.AddSingleton(modules.Object);
                    services.AddSingleton(delivery.Object);
                })
        );
        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        var csrf = await client.GetFromJsonAsync<CsrfTokenView>("/api/auth/csrf");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", csrf!.Token);

        using var response = await client.PostAsJsonAsync(
            "/api/patient-portal/session/gabinete/link",
            new { email = "pessoa@example.invalid" }
        );
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task Session_returns_portal_view_with_own_contact()
    {
        using var root = new ControllerTests.ControllerFactory();
        var identity = new Mock<IPatientPortalIdentity>();
        const string email = "pessoa@example.invalid";
        const string slug = "gabinete";
        var used = false;
        var tokenFromEmail = "";
        var booking = new Mock<IOnlineBookingRepository>();
        var target = new PublicBookingTarget(root.ClinicId, root.ClinicId);
        booking
            .Setup(x => x.FindEnabledBySlugAsync(slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync(target);
        booking
            .Setup(x => x.FindPublicAccessBySlugAsync(slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync(target);
        booking
            .Setup(x => x.GetPortalOwnContactAsync(target, "account", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PortalOwnContact("Ana Silva", "918000041"));
        var modules = new Mock<IOrganizationModules>();
        modules
            .Setup(x =>
                x.HasModuleAsync(root.ClinicId, OnlineBookingModule.Code, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(true);
        var delivery = new Mock<IPatientPortalLinkDelivery>();
        delivery.Setup(x => x.IsReady(It.IsAny<Guid>())).Returns(true);
        delivery
            .Setup(x =>
                x.SendAsync(
                    root.ClinicId,
                    email,
                    It.IsAny<Uri>(),
                    It.IsAny<CancellationToken>(),
                    It.IsAny<string?>()
                )
            )
            .Callback<Guid, string, Uri, CancellationToken, string?>(
                (_, _, link, _, _) =>
                {
                    tokenFromEmail = link.Fragment["#link=".Length..];
                    if (tokenFromEmail.Contains('&'))
                    {
                        tokenFromEmail = tokenFromEmail[..tokenFromEmail.IndexOf('&')];
                    }
                }
            )
            .ReturnsAsync(true);
        identity
            .Setup(x =>
                x.IssueLinkAsync(root.ClinicId, email, It.IsAny<string>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(true);
        identity
            .Setup(x => x.RedeemLinkAsync(root.ClinicId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                (Guid clinicId, string token, CancellationToken ct) =>
                {
                    if (used || token != tokenFromEmail)
                    {
                        return null;
                    }

                    used = true;
                    return new PatientPortalCredential("account", "stamp", email);
                }
            );
        identity.Setup(x => x.IsCurrentAsync(root.ClinicId, "account", "stamp")).ReturnsAsync(true);

        using var factory = root.WithWebHostBuilder(builder =>
            builder
                .UseSetting("PatientPortal:PublicOrigin", "https://example.invalid")
                .ConfigureTestServices(services =>
                {
                    services.AddSingleton(identity.Object);
                    services.AddSingleton(booking.Object);
                    services.AddSingleton(modules.Object);
                    services.AddSingleton(delivery.Object);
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
        var csrf = await client.GetFromJsonAsync<CsrfTokenView>("/api/auth/csrf");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", csrf!.Token);
        Assert.Equal(
            HttpStatusCode.Accepted,
            (
                await client.PostAsJsonAsync("/api/patient-portal/session/gabinete/link", new { email })
            ).StatusCode
        );
        var login = await client.PostAsJsonAsync(
            "/api/patient-portal/session/gabinete/redeem",
            new { token = tokenFromEmail }
        );
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);

        var view = await client.GetFromJsonAsync<PatientPortalSessionView>(
            "/api/patient-portal/session/gabinete"
        );
        Assert.NotNull(view);
        Assert.False(string.IsNullOrWhiteSpace(view!.Token));
        Assert.NotNull(view.Contact);
        Assert.Equal(email, view.Contact!.Email);
        Assert.Equal("Ana Silva", view.Contact.Name);
        Assert.Equal("918000041", view.Contact.Phone);
    }

    [Fact]
    public async Task Session_returns_null_contact_fields_without_own_pending_request()
    {
        using var root = new ControllerTests.ControllerFactory();
        var identity = new Mock<IPatientPortalIdentity>();
        const string email = "pessoa@example.invalid";
        const string slug = "gabinete";
        var used = false;
        var tokenFromEmail = "";
        var booking = new Mock<IOnlineBookingRepository>();
        var target = new PublicBookingTarget(root.ClinicId, root.ClinicId);
        booking
            .Setup(x => x.FindEnabledBySlugAsync(slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync(target);
        booking
            .Setup(x => x.FindPublicAccessBySlugAsync(slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync(target);
        booking
            .Setup(x => x.GetPortalOwnContactAsync(target, "account", It.IsAny<CancellationToken>()))
            .ReturnsAsync((PortalOwnContact?)null);
        var modules = new Mock<IOrganizationModules>();
        modules
            .Setup(x =>
                x.HasModuleAsync(root.ClinicId, OnlineBookingModule.Code, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(true);
        var delivery = new Mock<IPatientPortalLinkDelivery>();
        delivery.Setup(x => x.IsReady(It.IsAny<Guid>())).Returns(true);
        delivery
            .Setup(x =>
                x.SendAsync(
                    root.ClinicId,
                    email,
                    It.IsAny<Uri>(),
                    It.IsAny<CancellationToken>(),
                    It.IsAny<string?>()
                )
            )
            .Callback<Guid, string, Uri, CancellationToken, string?>(
                (_, _, link, _, _) =>
                {
                    tokenFromEmail = link.Fragment["#link=".Length..];
                    if (tokenFromEmail.Contains('&'))
                    {
                        tokenFromEmail = tokenFromEmail[..tokenFromEmail.IndexOf('&')];
                    }
                }
            )
            .ReturnsAsync(true);
        identity
            .Setup(x =>
                x.IssueLinkAsync(root.ClinicId, email, It.IsAny<string>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(true);
        identity
            .Setup(x => x.RedeemLinkAsync(root.ClinicId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                (Guid clinicId, string token, CancellationToken ct) =>
                {
                    if (used || token != tokenFromEmail)
                    {
                        return null;
                    }

                    used = true;
                    return new PatientPortalCredential("account", "stamp", email);
                }
            );
        identity.Setup(x => x.IsCurrentAsync(root.ClinicId, "account", "stamp")).ReturnsAsync(true);

        using var factory = root.WithWebHostBuilder(builder =>
            builder
                .UseSetting("PatientPortal:PublicOrigin", "https://example.invalid")
                .ConfigureTestServices(services =>
                {
                    services.AddSingleton(identity.Object);
                    services.AddSingleton(booking.Object);
                    services.AddSingleton(modules.Object);
                    services.AddSingleton(delivery.Object);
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
        var csrf = await client.GetFromJsonAsync<CsrfTokenView>("/api/auth/csrf");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", csrf!.Token);
        Assert.Equal(
            HttpStatusCode.Accepted,
            (
                await client.PostAsJsonAsync("/api/patient-portal/session/gabinete/link", new { email })
            ).StatusCode
        );
        var login = await client.PostAsJsonAsync(
            "/api/patient-portal/session/gabinete/redeem",
            new { token = tokenFromEmail }
        );
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);

        var view = await client.GetFromJsonAsync<PatientPortalSessionView>(
            "/api/patient-portal/session/gabinete"
        );
        Assert.NotNull(view);
        Assert.Equal(email, view!.Contact!.Email);
        Assert.Null(view.Contact.Name);
        Assert.Null(view.Contact.Phone);
    }

    [Fact]
    public async Task Public_booking_requests_alias_requires_portal_session()
    {
        using var root = new ControllerTests.ControllerFactory();
        var identity = new Mock<IPatientPortalIdentity>();
        var booking = new Mock<IOnlineBookingRepository>();
        var target = new PublicBookingTarget(root.ClinicId, root.ClinicId);
        var otherClinic = Guid.NewGuid();
        booking
            .Setup(x => x.FindEnabledBySlugAsync("gabinete", It.IsAny<CancellationToken>()))
            .ReturnsAsync(target);
        booking
            .Setup(x => x.FindPublicAccessBySlugAsync("gabinete", It.IsAny<CancellationToken>()))
            .ReturnsAsync(target);
        booking
            .Setup(x => x.FindEnabledBySlugAsync("outro", It.IsAny<CancellationToken>()))
            .ReturnsAsync(target with { ClinicId = otherClinic });
        booking
            .Setup(x => x.FindPublicAccessBySlugAsync("outro", It.IsAny<CancellationToken>()))
            .ReturnsAsync(target with { ClinicId = otherClinic });
        var modules = new Mock<IOrganizationModules>();
        modules
            .Setup(x =>
                x.HasModuleAsync(root.ClinicId, OnlineBookingModule.Code, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(true);
        var receipt = new OnlineBookingReceipt(
            "TESTE123",
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow.AddMinutes(30),
            "Avaliação",
            "Ana"
        );
        booking
            .Setup(x =>
                x.ExecuteRequestAsync(
                    target.ClinicId,
                    "portal-test",
                    It.IsAny<string>(),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<Func<Task<It.IsAnyType>>>(),
                    It.IsAny<Func<It.IsAnyType, Task<OnlineBookingReceipt>>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(receipt);

        using var factory = root.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(identity.Object);
                services.AddSingleton(booking.Object);
                services.AddSingleton(modules.Object);
            })
        );
        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );

        // Missing CSRF -> 400
        using var noCsrfReq = new HttpRequestMessage(HttpMethod.Post, "/api/public/booking/gabinete/requests")
        {
            Content = JsonContent.Create(
                new OnlineBookingRequest(
                    Guid.NewGuid(),
                    null,
                    DateTimeOffset.UtcNow.ToString("O"),
                    "P",
                    "918000041",
                    null,
                    true
                )
            ),
        };
        noCsrfReq.Headers.Add("Idempotency-Key", "k1");
        using var noCsrf = await client.SendAsync(noCsrfReq);
        Assert.Equal(HttpStatusCode.Unauthorized, noCsrf.StatusCode);

        var csrf = await client.GetFromJsonAsync<CsrfTokenView>("/api/auth/csrf");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", csrf!.Token);

        // Anonymous with CSRF -> 401
        using var anonReq = new HttpRequestMessage(HttpMethod.Post, "/api/public/booking/gabinete/requests")
        {
            Content = JsonContent.Create(
                new OnlineBookingRequest(
                    Guid.NewGuid(),
                    null,
                    DateTimeOffset.UtcNow.ToString("O"),
                    "P",
                    "918000041",
                    null,
                    true
                )
            ),
        };
        anonReq.Headers.Add("Idempotency-Key", "k2");
        using var anon = await client.SendAsync(anonReq);
        Assert.Equal(HttpStatusCode.Unauthorized, anon.StatusCode);
    }

    [Theory]
    [InlineData("/api/public/booking/gabinete/requests", false)]
    [InlineData("/api/patient-portal/session/gabinete/requests", true)]
    public async Task Booking_requires_portal_csrf_even_with_staff_session(string bookingPath, bool withStaff)
    {
        using var root = new ControllerTests.ControllerFactory();
        var identity = new Mock<IPatientPortalIdentity>();
        const string email = "pessoa@example.invalid";
        const string slug = "gabinete";
        var used = false;
        var tokenFromEmail = "";
        var booking = new Mock<IOnlineBookingRepository>();
        var target = new PublicBookingTarget(root.ClinicId, root.ClinicId);
        var otherClinic = Guid.NewGuid();
        booking
            .Setup(x => x.FindEnabledBySlugAsync(slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync(target);
        booking
            .Setup(x => x.FindPublicAccessBySlugAsync(slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync(target);
        booking
            .Setup(x => x.FindEnabledBySlugAsync("outro", It.IsAny<CancellationToken>()))
            .ReturnsAsync(target with { ClinicId = otherClinic });
        booking
            .Setup(x => x.FindPublicAccessBySlugAsync("outro", It.IsAny<CancellationToken>()))
            .ReturnsAsync(target with { ClinicId = otherClinic });
        var modules = new Mock<IOrganizationModules>();
        modules
            .Setup(x =>
                x.HasModuleAsync(root.ClinicId, OnlineBookingModule.Code, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(true);
        var receipt = new OnlineBookingReceipt(
            "TESTE123",
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow.AddMinutes(30),
            "Avaliação",
            "Ana"
        );
        booking
            .Setup(x =>
                x.ExecuteRequestAsync(
                    target.ClinicId,
                    "kok",
                    It.IsAny<string>(),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<Func<Task<It.IsAnyType>>>(),
                    It.IsAny<Func<It.IsAnyType, Task<OnlineBookingReceipt>>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(receipt);
        var delivery = new Mock<IPatientPortalLinkDelivery>();
        delivery.Setup(x => x.IsReady(It.IsAny<Guid>())).Returns(true);
        delivery
            .Setup(x =>
                x.SendAsync(
                    root.ClinicId,
                    email,
                    It.IsAny<Uri>(),
                    It.IsAny<CancellationToken>(),
                    It.IsAny<string?>()
                )
            )
            .Callback<Guid, string, Uri, CancellationToken, string?>(
                (_, _, link, _, _) =>
                {
                    tokenFromEmail = link.Fragment["#link=".Length..];
                    if (tokenFromEmail.Contains('&'))
                    {
                        tokenFromEmail = tokenFromEmail[..tokenFromEmail.IndexOf('&')];
                    }
                }
            )
            .ReturnsAsync(true);
        identity
            .Setup(x =>
                x.IssueLinkAsync(root.ClinicId, email, It.IsAny<string>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(true);
        identity
            .Setup(x => x.RedeemLinkAsync(root.ClinicId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                (Guid clinicId, string token, CancellationToken ct) =>
                {
                    if (used || token != tokenFromEmail)
                    {
                        return null;
                    }

                    used = true;
                    return new PatientPortalCredential("account", "stamp", email);
                }
            );
        identity.Setup(x => x.IsCurrentAsync(root.ClinicId, "account", "stamp")).ReturnsAsync(true);

        using var factory = root.WithWebHostBuilder(builder =>
            builder
                .UseSetting("PatientPortal:PublicOrigin", "https://example.invalid")
                .ConfigureTestServices(services =>
                {
                    services.AddSingleton(identity.Object);
                    services.AddSingleton(booking.Object);
                    services.AddSingleton(modules.Object);
                    services.AddSingleton(delivery.Object);
                    services.PostConfigure<AuthenticationOptions>(o =>
                    {
                        o.DefaultAuthenticateScheme = IdentityConstants.ApplicationScheme;
                        o.DefaultChallengeScheme = IdentityConstants.ApplicationScheme;
                    });
                    services.PostConfigure<CookieAuthenticationOptions>(
                        IdentityConstants.ApplicationScheme,
                        o => o.Events.OnValidatePrincipal = _ => Task.CompletedTask
                    );
                })
        );
        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        if (withStaff)
        {
            var scheme = IdentityConstants.ApplicationScheme;
            var options = factory
                .Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
                .Get(scheme);
            var principal = new ClaimsPrincipal(
                new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "staff-account")], scheme)
            );
            var ticket = new AuthenticationTicket(
                principal,
                new AuthenticationProperties { ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(5) },
                scheme
            );
            client.DefaultRequestHeaders.Add(
                "Cookie",
                $"{options.Cookie.Name}={options.TicketDataFormat.Protect(ticket)}"
            );
        }

        var csrf = await client.GetFromJsonAsync<CsrfTokenView>("/api/auth/csrf");
        Assert.Equal(withStaff ? "staff-account" : null, csrf!.UserId);
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", csrf!.Token);
        Assert.Equal(
            HttpStatusCode.Accepted,
            (
                await client.PostAsJsonAsync("/api/patient-portal/session/gabinete/link", new { email })
            ).StatusCode
        );
        var login = await client.PostAsJsonAsync(
            "/api/patient-portal/session/gabinete/redeem",
            new { token = tokenFromEmail }
        );
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);

        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        var portalCsrf = (
            await client.GetFromJsonAsync<PatientPortalSessionView>("/api/patient-portal/session/gabinete")
        )!.Token;

        // Portal cookie for a different clinic -> 401
        using var diffReq = new HttpRequestMessage(HttpMethod.Post, "/api/public/booking/outro/requests")
        {
            Content = JsonContent.Create(
                new OnlineBookingRequest(
                    Guid.NewGuid(),
                    null,
                    DateTimeOffset.UtcNow.ToString("O"),
                    "P",
                    "918000041",
                    null,
                    true
                )
            ),
        };
        diffReq.Headers.Add("X-CSRF-TOKEN", portalCsrf!);
        diffReq.Headers.Add("Idempotency-Key", "kdiff");
        using var diff = await client.SendAsync(diffReq);
        Assert.Equal(HttpStatusCode.Unauthorized, diff.StatusCode);

        // A token from the pre-portal principal is invalid for the portal request.
        using var wrongCsrfReq = new HttpRequestMessage(HttpMethod.Post, bookingPath)
        {
            Content = JsonContent.Create(
                new OnlineBookingRequest(
                    Guid.NewGuid(),
                    null,
                    DateTimeOffset.UtcNow.ToString("O"),
                    "P",
                    "918000041",
                    null,
                    true
                )
            ),
        };
        wrongCsrfReq.Headers.Add("X-CSRF-TOKEN", csrf.Token);
        wrongCsrfReq.Headers.Add("Idempotency-Key", "kok");
        using var wrongCsrf = await client.SendAsync(wrongCsrfReq);
        Assert.Equal(HttpStatusCode.BadRequest, wrongCsrf.StatusCode);
        var problem = await wrongCsrf.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("CsrfInvalid", problem.GetProperty("code").GetString());

        // Fetch a fresh portal token and retry with the same idempotency key.
        var refreshedCsrf = (
            await client.GetFromJsonAsync<PatientPortalSessionView>("/api/patient-portal/session/gabinete")
        )!.Token;
        using var okReq = new HttpRequestMessage(HttpMethod.Post, bookingPath)
        {
            Content = JsonContent.Create(
                new OnlineBookingRequest(
                    Guid.NewGuid(),
                    null,
                    DateTimeOffset.UtcNow.ToString("O"),
                    "P",
                    "918000041",
                    null,
                    true
                )
            ),
        };
        okReq.Headers.Add("X-CSRF-TOKEN", refreshedCsrf!);
        okReq.Headers.Add("Idempotency-Key", "kok");
        using var ok = await client.SendAsync(okReq);
        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
        Assert.Equal(receipt, await ok.Content.ReadFromJsonAsync<OnlineBookingReceipt>());
    }
}
