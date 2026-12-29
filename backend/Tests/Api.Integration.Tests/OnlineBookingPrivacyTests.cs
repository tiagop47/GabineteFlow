using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class OnlineBookingPrivacyTests
{
    [Fact]
    public void An_omitted_notice_is_preserved_and_an_empty_one_removes_it()
    {
        var settings = new OnlineBookingSettings(Guid.NewGuid(), "gabinete");
        const string notice = "Responsável: Gabinete de teste.";
        settings.Update(false, "gabinete", 0, 30, [], null, $" {notice}\n");
        settings.Update(false, "gabinete", 0, 30, [], "Outra apresentação");
        Assert.Equal(notice, settings.PrivacyNotice);
        Assert.Throws<DomainException>(() =>
            settings.Update(
                false,
                "gabinete",
                0,
                30,
                [],
                null,
                new string('a', OnlineBookingSettings.PrivacyNoticeMaxLength + 1)
            )
        );
        Assert.Equal(notice, settings.PrivacyNotice);
        settings.Update(false, "gabinete", 0, 30, [], null, " ");
        Assert.Null(settings.PrivacyNotice);
    }

    [Fact]
    public async Task Public_notice_uses_the_requested_clinic_and_respects_publication_and_license()
    {
        using var root = new ControllerTests.ControllerFactory();
        var booking = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        var modules = new Mock<IOrganizationModules>();
        var licensed = true;
        var service = Guid.NewGuid();
        var first = SetupClinic("primeiro", "Gabinete A");
        var second = SetupClinic("segundo", "Gabinete B");
        modules
            .Setup(x =>
                x.HasModuleAsync(root.ClinicId, OnlineBookingModule.Code, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(() => licensed);
        using var factory = root.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IOnlineBookingRepository>();
                services.AddSingleton(booking.Object);
                services.RemoveAll<IOrganizationModules>();
                services.AddSingleton(modules.Object);
            })
        );
        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") }
        );
        using var response = await client.GetAsync("/api/public/booking/primeiro/privacy");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Gabinete A", Assert.Single(body.EnumerateObject()).Value.GetString());
        var other = await client.GetFromJsonAsync<PublicBookingPrivacy>(
            "/api/public/booking/segundo/privacy"
        );
        Assert.Equal("Gabinete B", other!.PrivacyNotice);
        second.Update(false, "segundo", 0, 30, [service], null);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.GetAsync("/api/public/booking/segundo/privacy")).StatusCode
        );
        licensed = false;
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.GetAsync("/api/public/booking/primeiro/privacy")).StatusCode
        );
        Assert.Equal("Gabinete A", first.PrivacyNotice);

        OnlineBookingSettings SetupClinic(string slug, string notice)
        {
            var clinicId = Guid.NewGuid();
            var settings = new OnlineBookingSettings(clinicId, slug);
            settings.Update(true, slug, 0, 30, [service], null, notice);
            booking
                .Setup(x => x.FindPublicAccessBySlugAsync(slug, It.IsAny<CancellationToken>()))
                .ReturnsAsync(() =>
                    settings.Enabled ? new PublicBookingTarget(clinicId, root.ClinicId) : null
                );
            booking
                .Setup(x => x.GetSettingsAsync(clinicId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(settings);
            return settings;
        }
    }
}
