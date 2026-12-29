using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using GabineteFlow.Api.PatientPortal;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class PatientPortalEquipmentTests : IDisposable
{
    private const string Slug = "gabinete";
    private const string Path = "/api/public/patient-portal/gabinete/equipment";
    private const string OwnerId = "portal-owner";
    private const string Email = "pessoa@example.invalid";
    private const string Stamp = "portal-stamp";
    private static readonly DateTimeOffset Now = new(2026, 11, 22, 12, 0, 0, TimeSpan.Zero);
    private readonly ControllerTests.ControllerFactory _root = new();
    private readonly Mock<IOnlineBookingRepository> _booking = new(MockBehavior.Strict);
    private readonly Mock<IEquipmentRepository> _equipment = new(MockBehavior.Strict);
    private readonly Mock<IPatientPortalIdentity> _identity = new(MockBehavior.Strict);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Equipment_rejects_requests_without_a_portal_cookie(bool authenticatedStaff)
    {
        using var client = CreateClient(null, null);
        if (authenticatedStaff)
        {
            client.DefaultRequestHeaders.Add("X-Test-Role", "Admin");
        }

        using var response = await client.GetAsync(Path);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        _equipment.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Equipment_requires_the_online_booking_module()
    {
        using var client = CreateClient(_root.ClinicId, Email, licensed: false);
        using var response = await client.GetAsync(Path);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        _equipment.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(Email, true, true)]
    [InlineData(null, false, true)]
    [InlineData(" ", false, true)]
    [InlineData(Email, false, false)]
    public async Task Equipment_requires_a_current_portal_session_for_this_clinic_with_a_verified_email(
        string? email,
        bool otherClinic,
        bool isCurrent
    )
    {
        using var client = CreateClient(otherClinic ? Guid.NewGuid() : _root.ClinicId, email, isCurrent);
        using var response = await client.GetAsync(Path);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        _equipment.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Equipment_returns_only_published_catalog_and_aggregate_fields()
    {
        var clinicId = _root.ClinicId;
        var machine = Guid.NewGuid();
        var maintenance = Guid.NewGuid();
        var withoutWindow = Guid.NewGuid();
        var low = Guid.NewGuid();
        var moderate = Guid.NewGuid();
        var moderateMinimum = Guid.NewGuid();
        var unpublished = Guid.NewGuid();
        var serviceId = Guid.NewGuid();
        var unrelatedServiceId = Guid.NewGuid();
        var imageUrl = $"/api/public/booking/{Slug}/images/{machine}";
        Guid[] catalogIds = [machine, maintenance, withoutWindow, low, moderateMinimum, moderate];
        var settings = new OnlineBookingSettings(clinicId, Slug);
        settings.Update(true, Slug, 0, 30, [serviceId, unrelatedServiceId], null);
        _booking
            .Setup(x => x.GetSettingsAsync(clinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        _booking
            .Setup(x => x.ListPublishedEquipmentForBookingAsync(clinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new PublicPractitioner(machine, "Máquina A", imageUrl),
                new PublicPractitioner(maintenance, "Máquina B"),
                new PublicPractitioner(withoutWindow, "Máquina C"),
                new PublicPractitioner(low, "Máquina D"),
                new PublicPractitioner(moderateMinimum, "Máquina F"),
                new PublicPractitioner(moderate, "máquina E"),
            ]);
        _booking
            .Setup(x => x.ListServicesAsync(clinicId, settings.ServiceIds, It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new PublicService(serviceId, "Treino", 45, machine),
                new PublicService(unrelatedServiceId, "Outro serviço", 30),
            ]);
        _root
            .Repository.Setup(x => x.GetWorkspaceAsync(clinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WorkspaceView(clinicId, "Gabinete", "Europe/Lisbon"));
        _equipment
            .Setup(x =>
                x.GetUtilizationAsync(
                    clinicId,
                    new DateOnly(2026, 11, 16),
                    new DateOnly(2026, 11, 22),
                    new DateTimeOffset(2026, 11, 16, 0, 0, 0, TimeSpan.Zero),
                    Now,
                    Now,
                    It.Is<IReadOnlyList<Guid>>(ids => ids.SequenceEqual(catalogIds)),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync([
                Usage(machine, 125) with
                {
                    PublicDescription = "  Para treino de força.  ",
                },
                Usage(maintenance, 80) with
                {
                    InMaintenance = true,
                },
                Usage(withoutWindow, null) with
                {
                    AvailableHours = 0,
                },
                Usage(low, 34.9) with
                {
                    PublicDescription = "  ",
                },
                Usage(moderate, 70),
                Usage(moderateMinimum, 35) with
                {
                    PublicDescription = "",
                },
                Usage(unpublished, 5) with
                {
                    Published = false,
                },
            ]);

        using var client = CreateClient(clinicId, Email);
        using var response = await client.GetAsync(Path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        AssertFields(body, "generatedAt", "items");
        Assert.Equal(Now, body.GetProperty("generatedAt").GetDateTimeOffset());
        var items = body.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(
            [low, moderate, moderateMinimum, machine, withoutWindow, maintenance],
            items.Select(x => x.GetProperty("id").GetGuid())
        );
        foreach (var item in items)
        {
            AssertFields(
                item,
                "demandLevel",
                "id",
                "imageUrl",
                "inMaintenance",
                "name",
                "periodLabel",
                "publicDescription",
                "services",
                "utilizationPercent"
            );
            Assert.Equal("Últimos 7 dias", item.GetProperty("periodLabel").GetString());
        }

        Assert.Equal(
            new decimal?[] { 34.9m, 70, 35, 100, null, null },
            items
                .Select(x => x.GetProperty("utilizationPercent"))
                .Select(x => x.ValueKind == JsonValueKind.Null ? (decimal?)null : x.GetDecimal())
        );
        Assert.Equal(
            ["low", "moderate", "moderate", "high", "unavailable", "unavailable"],
            items.Select(x => x.GetProperty("demandLevel").GetString())
        );
        Assert.True(items[^1].GetProperty("inMaintenance").GetBoolean());
        var machineItem = Assert.Single(items, x => x.GetProperty("id").GetGuid() == machine);
        Assert.Equal("Para treino de força.", machineItem.GetProperty("publicDescription").GetString());
        Assert.Equal(imageUrl, machineItem.GetProperty("imageUrl").GetString());
        var service = Assert.Single(machineItem.GetProperty("services").EnumerateArray());
        AssertFields(service, "durationMinutes", "id", "name");
        Assert.Equal(serviceId, service.GetProperty("id").GetGuid());
        Assert.Equal("Treino", service.GetProperty("name").GetString());
        Assert.Equal(45, service.GetProperty("durationMinutes").GetInt32());
        Assert.All(
            items.Where(x => x.GetProperty("id").GetGuid() != machine),
            item =>
            {
                Assert.Equal(JsonValueKind.Null, item.GetProperty("publicDescription").ValueKind);
                Assert.Equal(JsonValueKind.Null, item.GetProperty("imageUrl").ValueKind);
                Assert.Empty(item.GetProperty("services").EnumerateArray());
            }
        );
    }

    private HttpClient CreateClient(
        Guid? sessionClinic,
        string? email,
        bool isCurrent = true,
        bool licensed = true
    )
    {
        var target = new PublicBookingTarget(_root.ClinicId, Guid.NewGuid());
        _booking
            .Setup(x => x.FindPublicAccessBySlugAsync(Slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync(target);
        var modules = new Mock<IOrganizationModules>(MockBehavior.Strict);
        modules
            .Setup(x =>
                x.HasModuleAsync(
                    target.OrganizationId,
                    OnlineBookingModule.Code,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(licensed);
        var factory = _root.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(_booking.Object);
                services.AddSingleton(_equipment.Object);
                services.AddSingleton(_identity.Object);
                services.AddSingleton(modules.Object);
                services.AddSingleton<TimeProvider>(new FixedTimeProvider());
            })
        );
        var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        if (sessionClinic is { } clinicId)
        {
            _identity.Setup(x => x.IsCurrentAsync(clinicId, OwnerId, Stamp)).ReturnsAsync(isCurrent);
            var options = factory
                .Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
                .Get(PatientPortalSession.Scheme);
            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, OwnerId),
                new(ClaimTypes.Role, IPatientPortalIdentity.Role),
                new(PatientPortalSession.Stamp, Stamp),
                new(PatientPortalSession.Clinic, clinicId.ToString()),
            };
            if (email is not null)
            {
                claims.Add(new Claim(PatientPortalSession.VerifiedEmail, email));
            }

            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, PatientPortalSession.Scheme));
            var ticket = new AuthenticationTicket(principal, PatientPortalSession.Scheme);
            client.DefaultRequestHeaders.Add(
                "Cookie",
                $"{options.Cookie.Name}={options.TicketDataFormat.Protect(ticket)}"
            );
        }

        return client;
    }

    private static EquipmentUtilizationItem Usage(Guid id, double? percent)
    {
        return new EquipmentUtilizationItem(
            id,
            "Internal name",
            true,
            false,
            true,
            null,
            1,
            1,
            2,
            3,
            8,
            percent,
            Now.AddHours(1),
            1
        );
    }

    private static void AssertFields(JsonElement element, params string[] fields)
    {
        Assert.Equal(fields, element.EnumerateObject().Select(x => x.Name).Order(StringComparer.Ordinal));
    }

    public void Dispose()
    {
        _root.Dispose();
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()
        {
            return Now;
        }
    }
}
