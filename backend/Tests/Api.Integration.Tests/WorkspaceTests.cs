using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class WorkspaceTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public async Task Ticket_width_is_persisted_per_workspace_validated_and_checked_for_concurrent_changes()
    {
        using var client = await Login("admin");
        var original = (await client.GetFromJsonAsync<WorkspaceView>("/api/workspace"))!;
        var foreignClinicId = Guid.NewGuid();
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Clinics.Add(new(foreignClinicId, "Other printer"));
            await db.SaveChangesAsync();
        }
        var current = original;
        foreach (var width in new[] { 58, 80, 76 })
        {
            var change = new UpdateWorkspace(
                current.Name,
                current.TimeZone,
                current.Name,
                current.TimeZone,
                width,
                current.TicketWidthMm
            );
            using var updated = await Send(client, HttpMethod.Put, "/api/workspace", change);
            Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
            current = (await client.GetFromJsonAsync<WorkspaceView>("/api/workspace"))!;
            Assert.Equal(width, current.TicketWidthMm);
            if (width == 58)
            {
                using var stale = await Send(client, HttpMethod.Put, "/api/workspace", change);
                Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
            }
        }
        foreach (var width in new[] { 0, 39, 211 })
        {
            using var invalid = await Send(
                client,
                HttpMethod.Put,
                "/api/workspace",
                new UpdateWorkspace(
                    current.Name,
                    current.TimeZone,
                    current.Name,
                    current.TimeZone,
                    width,
                    current.TicketWidthMm
                )
            );
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        }
        // A legacy name/time-zone update must preserve the printer setting it did not send.
        using var legacy = await Send(
            client,
            HttpMethod.Put,
            "/api/workspace",
            new UpdateWorkspace(current.Name, current.TimeZone, current.Name, current.TimeZone)
        );
        Assert.Equal(HttpStatusCode.OK, legacy.StatusCode);
        Assert.Equal(76, (await client.GetFromJsonAsync<WorkspaceView>("/api/workspace"))!.TicketWidthMm);
        // A legacy update setting TicketWidthMm without Version or OriginalTicketWidthMm must not 412 when name/time zone match.
        using var legacyWidth = await Send(
            client,
            HttpMethod.Put,
            "/api/workspace",
            new UpdateWorkspace(
                current.Name,
                current.TimeZone,
                current.Name,
                current.TimeZone,
                TicketWidthMm: 58,
                OriginalTicketWidthMm: null,
                Version: null
            )
        );
        Assert.Equal(HttpStatusCode.OK, legacyWidth.StatusCode);
        Assert.Equal(58, (await client.GetFromJsonAsync<WorkspaceView>("/api/workspace"))!.TicketWidthMm);
        await using var verification = fixture.Factory.Services.CreateAsyncScope();
        var verifyDb = verification.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(
            80,
            (await verifyDb.Clinics.SingleAsync(clinic => clinic.Id == foreignClinicId)).TicketWidthMm
        );
    }

    private static async Task<HttpResponseMessage> Send(
        HttpClient client,
        HttpMethod method,
        string path,
        object value
    )
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(value) };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        return await client.SendAsync(request);
    }

    private async Task<HttpClient> Login(string username)
    {
        var client = fixture.Client();
        Assert.Equal(
            HttpStatusCode.NoContent,
            (
                await Send(
                    client,
                    HttpMethod.Post,
                    "/api/auth/login",
                    new { username, password = fixture.Password }
                )
            ).StatusCode
        );
        return client;
    }

    [PostgresFact]
    public async Task Admin_updates_current_workspace_persists_audit_and_rejects_stale_or_invalid_changes()
    {
        using var client = await Login("admin");
        var original = (await client.GetFromJsonAsync<WorkspaceView>("/api/workspace"))!;
        var change = new UpdateWorkspace(
            "Gabinete de teste",
            "Atlantic/Azores",
            original.Name,
            original.TimeZone
        );
        Assert.Equal(
            HttpStatusCode.OK,
            (await Send(client, HttpMethod.Put, "/api/workspace", change)).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.PreconditionFailed,
            (await Send(client, HttpMethod.Put, "/api/workspace", change)).StatusCode
        );
        using var nextClient = await Login("admin");
        var saved = (await nextClient.GetFromJsonAsync<WorkspaceView>("/api/workspace"))!;
        Assert.Equal(fixture.ClinicId, saved.Id);
        Assert.Equal(change.Name, saved.Name);
        Assert.Equal(change.TimeZone, saved.TimeZone);
        var session = await nextClient.GetFromJsonAsync<JsonElement>("/api/auth/me");
        Assert.Equal(saved.Name, session.GetProperty("clinicName").GetString());
        Assert.Equal(saved.TimeZone, session.GetProperty("timeZone").GetString());
        var current = change with { OriginalName = saved.Name, OriginalTimeZone = saved.TimeZone };
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await Send(client, HttpMethod.Put, "/api/workspace", current with { Name = " " })).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (
                await Send(
                    client,
                    HttpMethod.Put,
                    "/api/workspace",
                    current with
                    {
                        TimeZone = "Invalid/Zone",
                    }
                )
            ).StatusCode
        );
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.True(
            await db.AuditEntries.AnyAsync(a =>
                a.ClinicId == fixture.ClinicId && a.Action == "Workspace.Updated"
            )
        );
    }

    [PostgresFact]
    public async Task Workspace_requires_authentication_and_only_admin_can_change_it()
    {
        using var anonymous = fixture.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/workspace")).StatusCode);
        using var reception = await Login("reception");
        var original = (await reception.GetFromJsonAsync<WorkspaceView>("/api/workspace"))!;
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (
                await Send(
                    reception,
                    HttpMethod.Put,
                    "/api/workspace",
                    new UpdateWorkspace("Forbidden", "UTC", original.Name, original.TimeZone)
                )
            ).StatusCode
        );
    }
}
