using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

public sealed partial class SigningTests
{
    [PostgresFact]
    public async Task Same_tablet_team_cookie_is_locked_while_signing_and_only_the_pin_exit_gives_it_back()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var leaderMember = await LeaderMember(leader);
        using (
            var pin = await Send(
                leader,
                HttpMethod.Put,
                $"/api/team/members/{leaderMember}/pin",
                new { pin = "135790" }
            )
        )
        {
            Assert.Equal(HttpStatusCode.NoContent, pin.StatusCode);
        }

        var patient = await Patient(leader);
        var (id, secret) = await CreateRequest(leader, patient);

        // Same browser: the team cookie is still there when the client takes the tablet.
        using (var opened = await Open(leader, id, secret))
        {
            Assert.Equal(HttpStatusCode.NoContent, opened.StatusCode);
        }

        foreach (
            var path in new[]
            {
                $"/api/patients/{patient}",
                "/api/auth/me",
                $"/api/documents/signing-requests?patientId={patient}",
            }
        )
        {
            using var locked = await leader.GetAsync(path);
            Assert.Equal(HttpStatusCode.Locked, locked.StatusCode);
            Assert.Contains("SigningModeActive", await locked.Content.ReadAsStringAsync());
        }

        using (
            var write = await Send(leader, HttpMethod.Post, $"/api/documents/signing-requests/{id}/cancel")
        )
        {
            Assert.Equal(HttpStatusCode.Locked, write.StatusCode);
        }

        using (var signing = await leader.GetAsync("/api/signing/session"))
        {
            Assert.Equal(HttpStatusCode.OK, signing.StatusCode);
        }

        using (var wrong = await SendSigning(leader, "/api/signing/session/unlock", new { pin = "0000" }))
        {
            Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
        }

        using (var still = await leader.GetAsync($"/api/patients/{patient}"))
        {
            Assert.Equal(HttpStatusCode.Locked, still.StatusCode);
        }

        using (
            var unlocked = await SendSigning(leader, "/api/signing/session/unlock", new { pin = "135790" })
        )
        {
            Assert.Equal(HttpStatusCode.NoContent, unlocked.StatusCode);
        }

        using (var back = await leader.GetAsync($"/api/patients/{patient}"))
        {
            Assert.Equal(HttpStatusCode.OK, back.StatusCode);
        }

        using (var ended = await leader.GetAsync("/api/signing/session"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, ended.StatusCode);
        }

        // An invalid/expired signing cookie is removed by the middleware and does not lock the team API.
        using var stale = new HttpRequestMessage(HttpMethod.Get, $"/api/patients/{patient}");
        stale.Headers.Add("Cookie", "__Host-GabineteFlow-Signing=tampered-or-expired-value");
        using var recovered = await leader.SendAsync(stale);
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
        Assert.Contains(
            recovered.Headers.GetValues("Set-Cookie"),
            c => c.StartsWith("__Host-GabineteFlow-Signing=;", StringComparison.Ordinal)
        );
    }

    [PostgresFact]
    public async Task A_session_closed_from_another_device_keeps_the_tablet_locked_until_the_pin_exit()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var leaderMember = await LeaderMember(leader);
        using (
            var pin = await Send(
                leader,
                HttpMethod.Put,
                $"/api/team/members/{leaderMember}/pin",
                new { pin = "135790" }
            )
        )
        {
            Assert.Equal(HttpStatusCode.NoContent, pin.StatusCode);
        }

        var patient = await Patient(leader);
        var (id, secret) = await CreateRequest(leader, patient);
        using var tablet = await Login(world);
        using var opened = await Open(tablet, id, secret);
        var signingCookiePair = SigningCookie(opened);

        using (
            var cancel = await Send(leader, HttpMethod.Post, $"/api/documents/signing-requests/{id}/cancel")
        )
        {
            Assert.Equal(HttpStatusCode.NoContent, cancel.StatusCode);
        }

        using (var gone = await tablet.GetAsync("/api/signing/session"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, gone.StatusCode);
        }

        using (var locked = await tablet.GetAsync($"/api/patients/{patient}"))
        {
            Assert.Equal(HttpStatusCode.Locked, locked.StatusCode);
        }

        using (
            var unlocked = await SendSigning(tablet, "/api/signing/session/unlock", new { pin = "135790" })
        )
        {
            Assert.Equal(HttpStatusCode.NoContent, unlocked.StatusCode);
        }

        using (var back = await tablet.GetAsync($"/api/patients/{patient}"))
        {
            Assert.Equal(HttpStatusCode.OK, back.StatusCode);
        }

        var request = await leader.GetFromJsonAsync<JsonElement>($"/api/documents/signing-requests/{id}");
        Assert.Equal("Cancelled", request.GetProperty("status").GetString());
        Assert.Equal("Cancelled", request.GetProperty("statusReason").GetString());

        await AssertStaleSigningCookieCleared(tablet, patient, signingCookiePair);
    }

    [PostgresFact]
    public async Task Team_cookie_stays_locked_after_request_expiry_and_grace_until_pin_unlock()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var world = await CreateWorld(clock);
        using var leader = await Login(world);
        var leaderMember = await LeaderMember(leader);
        using (
            var pin = await Send(
                leader,
                HttpMethod.Put,
                $"/api/team/members/{leaderMember}/pin",
                new { pin = "135790" }
            )
        )
        {
            Assert.Equal(HttpStatusCode.NoContent, pin.StatusCode);
        }

        var patient = await Patient(leader);
        var (id, secret) = await CreateRequest(leader, patient);

        using var opened = await Open(leader, id, secret);
        var signingCookiePair = SigningCookie(opened);

        // The old signing ticket lasted at most an hour. Use a configured team lifetime above the default.
        clock.Advance(TimeSpan.FromMinutes(75));

        using (var locked = await leader.GetAsync($"/api/patients/{patient}"))
        {
            Assert.Equal(HttpStatusCode.Locked, locked.StatusCode);
            Assert.Contains("SigningModeActive", await locked.Content.ReadAsStringAsync());
        }

        using (var expired = await leader.GetAsync("/api/signing/session"))
        {
            Assert.Equal(HttpStatusCode.Gone, expired.StatusCode);
        }

        clock.Advance(TimeSpan.FromHours(8));
        using (var stillLocked = await leader.GetAsync($"/api/patients/{patient}"))
        {
            Assert.Equal(HttpStatusCode.Locked, stillLocked.StatusCode);
        }

        // PIN exit still works after request expiry and releases the team session.
        using (
            var unlocked = await SendSigning(leader, "/api/signing/session/unlock", new { pin = "135790" })
        )
        {
            Assert.Equal(HttpStatusCode.NoContent, unlocked.StatusCode);
        }

        using (var back = await leader.GetAsync($"/api/patients/{patient}"))
        {
            Assert.Equal(HttpStatusCode.OK, back.StatusCode);
        }

        await AssertStaleSigningCookieCleared(leader, patient, signingCookiePair);
    }

    [PostgresFact]
    public async Task Tablet_exit_is_recorded_on_the_request_not_only_in_the_audit_log()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var leaderMember = await LeaderMember(leader);
        using (
            var pin = await Send(
                leader,
                HttpMethod.Put,
                $"/api/team/members/{leaderMember}/pin",
                new { pin = "135790" }
            )
        )
        {
            Assert.Equal(HttpStatusCode.NoContent, pin.StatusCode);
        }

        var patient = await Patient(leader);
        var (id, secret) = await CreateRequest(leader, patient);
        using var tablet = await Login(world);
        using (var opened = await Open(tablet, id, secret))
        {
            Assert.Equal(HttpStatusCode.NoContent, opened.StatusCode);
        }

        Assert.Null(await TabletExitedAtUtc(world, id));

        // A remote cancel ends document access but the tablet has not exited: still no exit recorded.
        using (
            var cancel = await Send(leader, HttpMethod.Post, $"/api/documents/signing-requests/{id}/cancel")
        )
        {
            Assert.Equal(HttpStatusCode.NoContent, cancel.StatusCode);
        }

        Assert.Null(await TabletExitedAtUtc(world, id));

        using (
            var unlocked = await SendSigning(tablet, "/api/signing/session/unlock", new { pin = "135790" })
        )
        {
            Assert.Equal(HttpStatusCode.NoContent, unlocked.StatusCode);
        }

        Assert.NotNull(await TabletExitedAtUtc(world, id));

        // Abandon is the other tablet exit and records the same state.
        var otherPatient = await Patient(leader);
        var (otherId, otherSecret) = await CreateRequest(leader, otherPatient);
        using var otherTablet = await Login(world);
        using (var openedOther = await Open(otherTablet, otherId, otherSecret))
        {
            Assert.Equal(HttpStatusCode.NoContent, openedOther.StatusCode);
        }

        using (var abandoned = await SendSigning(otherTablet, "/api/signing/session/abandon", new { }))
        {
            Assert.Equal(HttpStatusCode.NoContent, abandoned.StatusCode);
        }

        Assert.NotNull(await TabletExitedAtUtc(world, otherId));
    }

    private static async Task<DateTimeOffset?> TabletExitedAtUtc(World world, Guid id)
    {
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.SigningRequests.Where(x => x.Id == id).Select(x => x.TabletExitedAtUtc).SingleAsync();
    }

    private static string SigningCookie(HttpResponseMessage opened)
    {
        Assert.Equal(HttpStatusCode.NoContent, opened.StatusCode);
        return opened
            .Headers.GetValues("Set-Cookie")
            .Single(c => c.StartsWith("__Host-GabineteFlow-Signing=", StringComparison.Ordinal))
            .Split(';', 2)[0];
    }

    private static async Task AssertStaleSigningCookieCleared(
        HttpClient team,
        Guid patient,
        string signingCookiePair
    )
    {
        using var replay = new HttpRequestMessage(HttpMethod.Get, $"/api/patients/{patient}");
        replay.Headers.Add("Cookie", signingCookiePair);
        using var cleared = await team.SendAsync(replay);
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Contains(
            cleared.Headers.GetValues("Set-Cookie"),
            c => c.StartsWith("__Host-GabineteFlow-Signing=;", StringComparison.Ordinal)
        );
    }
}
