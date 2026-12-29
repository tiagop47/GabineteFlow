using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class TimeZoneChangeEndpointTests
{
    [Fact]
    public async Task Both_workspace_and_establishment_endpoints_surface_409_domain_rule_on_blocked_time_zone_change()
    {
        var establishments = new Mock<IOrganizationEstablishmentService>();
        establishments
            .Setup(x =>
                x.UpdateEstablishmentAsync(
                    It.IsAny<Guid>(),
                    It.IsAny<UpdateOrganizationEstablishment>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new ConflictException(ClinicTimeZoneChangeGuard.BlockedMessage));

        using var baseFactory = new ControllerTests.ControllerFactory();
        baseFactory
            .Repository.Setup(x =>
                x.UpdateWorkspaceAsync(
                    It.IsAny<ClinicContext>(),
                    It.IsAny<UpdateWorkspace>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new ConflictException(ClinicTimeZoneChangeGuard.BlockedMessage));

        using var factory = baseFactory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IOrganizationEstablishmentService>();
                services.AddSingleton(establishments.Object);
            })
        );
        using var admin = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        admin.DefaultRequestHeaders.Add("X-Test-Role", "Admin");

        using var workspaceResponse = await SendPut(
            admin,
            "/api/workspace",
            new UpdateWorkspace("Gabinete", "Atlantic/Azores", "Gabinete", "Europe/Lisbon")
        );
        Assert.Equal(HttpStatusCode.Conflict, workspaceResponse.StatusCode);
        var workspaceProblem = await workspaceResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("DomainRule", workspaceProblem.GetProperty("code").GetString());
        Assert.Equal(
            ClinicTimeZoneChangeGuard.BlockedMessage,
            workspaceProblem.GetProperty("title").GetString()
        );

        using var establishmentResponse = await SendPut(
            admin,
            $"/api/organization/establishments/{baseFactory.ClinicId}",
            new UpdateOrganizationEstablishment(
                "Gabinete",
                "Atlantic/Azores",
                true,
                "Gabinete",
                "Europe/Lisbon",
                true
            )
        );
        Assert.Equal(HttpStatusCode.Conflict, establishmentResponse.StatusCode);
        var establishmentProblem = await establishmentResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("DomainRule", establishmentProblem.GetProperty("code").GetString());
        Assert.Equal(
            ClinicTimeZoneChangeGuard.BlockedMessage,
            establishmentProblem.GetProperty("title").GetString()
        );
        establishments.Verify(
            x =>
                x.UpdateEstablishmentAsync(
                    baseFactory.ClinicId,
                    It.IsAny<UpdateOrganizationEstablishment>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    private static async Task<HttpResponseMessage> SendPut(HttpClient client, string path, object body)
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        using var request = new HttpRequestMessage(HttpMethod.Put, path)
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        return await client.SendAsync(request);
    }
}
