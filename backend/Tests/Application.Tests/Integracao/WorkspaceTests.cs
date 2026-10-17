using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Application.Tests.Integracao;

public sealed class WorkspaceTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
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
            HttpStatusCode.Conflict,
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
