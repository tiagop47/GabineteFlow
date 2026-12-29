using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace GabineteFlow.Api.Integration.Tests;

public sealed partial class SigningTests
{
    [PostgresFact]
    public async Task Unlock_only_accepts_the_pin_of_the_witness_or_the_issuer()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var leaderMember = await LeaderMember(leader);
        var reception = await Employee(world, leader, "Reception");
        var other = await Employee(world, leader, "Reception");
        foreach (
            var (member, pin) in new[]
            {
                (leaderMember, "135790"),
                (reception.Id, "2468"),
                (other.Id, "9999"),
            }
        )
        {
            using var set = await Send(
                leader,
                HttpMethod.Put,
                $"/api/team/members/{member}/pin",
                new { pin }
            );
            Assert.Equal(HttpStatusCode.NoContent, set.StatusCode);
        }

        var patient = await Patient(leader);
        Guid requestId;
        string secret;
        using (
            var created = await Send(
                leader,
                HttpMethod.Post,
                "/api/documents/signing-requests",
                new { patientId = patient, witnessStaffMemberId = reception.Id }
            )
        )
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var body = await created.Content.ReadFromJsonAsync<JsonElement>();
            requestId = body.GetProperty("requestId").GetGuid();
            secret = body.GetProperty("accessSecret").GetString()!;
        }

        using var tablet = await OpenedTablet(world, requestId, secret);

        // A third collaborator with access and the right PIN gets the same refusal as a wrong PIN.
        using var thirdParty = await SendSigning(
            tablet,
            "/api/signing/session/unlock",
            new { staffMemberId = other.Id, pin = "9999" }
        );
        Assert.Equal(HttpStatusCode.Forbidden, thirdParty.StatusCode);
        using var wrongPin = await SendSigning(tablet, "/api/signing/session/unlock", new { pin = "0000" });
        Assert.Equal(HttpStatusCode.Forbidden, wrongPin.StatusCode);
        var thirdPartyProblem = await thirdParty.Content.ReadFromJsonAsync<JsonElement>();
        var wrongProblem = await wrongPin.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(
            wrongProblem.GetProperty("title").GetString(),
            thirdPartyProblem.GetProperty("title").GetString()
        );

        // The issuer exits with actor=issuer; the witness exits by explicit staffMemberId on a new request.
        using (
            var issuer = await SendSigning(
                tablet,
                "/api/signing/session/unlock",
                new { actor = "issuer", pin = "135790" }
            )
        )
        {
            Assert.Equal(HttpStatusCode.NoContent, issuer.StatusCode);
        }

        var otherPatient = await Patient(leader);
        using var createdAgain = await Send(
            leader,
            HttpMethod.Post,
            "/api/documents/signing-requests",
            new { patientId = otherPatient, witnessStaffMemberId = reception.Id }
        );
        Assert.Equal(HttpStatusCode.Created, createdAgain.StatusCode);
        var again = await createdAgain.Content.ReadFromJsonAsync<JsonElement>();
        using var secondTablet = await OpenedTablet(
            world,
            again.GetProperty("requestId").GetGuid(),
            again.GetProperty("accessSecret").GetString()!
        );
        using (
            var witness = await SendSigning(
                secondTablet,
                "/api/signing/session/unlock",
                new { staffMemberId = reception.Id, pin = "2468" }
            )
        )
        {
            Assert.Equal(HttpStatusCode.NoContent, witness.StatusCode);
        }
    }

    [PostgresFact]
    public async Task Five_wrong_pins_cancel_the_request_and_lock_this_session_for_fifteen_minutes()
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
        using var tablet = await OpenedTablet(world, id, secret);

        for (var attempt = 0; attempt < 5; attempt++)
        {
            using var wrong = await SendSigning(tablet, "/api/signing/session/unlock", new { pin = "0000" });
            Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
        }

        // The request is cancelled with a technical reason and even the right PIN is refused meanwhile.
        using (var locked = await SendSigning(tablet, "/api/signing/session/unlock", new { pin = "135790" }))
        {
            Assert.Equal(HttpStatusCode.Forbidden, locked.StatusCode);
        }

        using (var session = await tablet.GetAsync("/api/signing/session"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, session.StatusCode);
        }

        var request = await leader.GetFromJsonAsync<JsonElement>($"/api/documents/signing-requests/{id}");
        Assert.Equal("Cancelled", request.GetProperty("status").GetString());
        Assert.Equal("PinAttemptsExceeded", request.GetProperty("statusReason").GetString());

        // Inside the same window the first session still refuses the right PIN…
        using (
            var stillLocked = await SendSigning(tablet, "/api/signing/session/unlock", new { pin = "135790" })
        )
        {
            Assert.Equal(HttpStatusCode.Forbidden, stillLocked.StatusCode);
        }

        // …but the member's PIN is not blocked elsewhere: a new request opens and unlocks right away,
        // well inside the fifteen minutes of the first request's lock.
        var otherPatient = await Patient(leader);
        var (otherId, otherSecret) = await CreateRequest(leader, otherPatient);
        using var otherTablet = await OpenedTablet(world, otherId, otherSecret);
        using (
            var otherUnlock = await SendSigning(
                otherTablet,
                "/api/signing/session/unlock",
                new { pin = "135790" }
            )
        )
        {
            Assert.Equal(HttpStatusCode.NoContent, otherUnlock.StatusCode);
        }

        clock.Advance(TimeSpan.FromMinutes(16));
        using (
            var unlocked = await SendSigning(tablet, "/api/signing/session/unlock", new { pin = "135790" })
        )
        {
            Assert.Equal(HttpStatusCode.NoContent, unlocked.StatusCode);
        }

        using (var ended = await tablet.GetAsync("/api/signing/session"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, ended.StatusCode);
        }
    }

    [PostgresFact]
    public async Task Credential_unlock_failures_accumulate_across_requests_and_only_lock_the_pin_exit()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var world = await CreateWorld(clock);
        using var leader = await Login(world);

        // Five wrong guesses per request: two locked requests reach the aggregate cap of ten.
        for (var request = 0; request < 2; request++)
        {
            var (id, secret) = await CreateRequest(leader, await Patient(leader));
            using var tablet = await OpenedTablet(world, id, secret);
            for (var attempt = 0; attempt < 5; attempt++)
            {
                using var wrong = await SendSigning(
                    tablet,
                    "/api/signing/session/unlock",
                    new { pin = "0000" }
                );
                Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
            }
        }

        // The credential itself is now locked: even the right PIN is refused on a fresh request,
        // while the collaborator keeps logging in and creating requests outside the tablet.
        var (thirdId, thirdSecret) = await CreateRequest(leader, await Patient(leader));
        using var thirdTablet = await OpenedTablet(world, thirdId, thirdSecret);
        using (
            var refused = await SendSigning(
                thirdTablet,
                "/api/signing/session/unlock",
                new { pin = "135790" }
            )
        )
        {
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        }

        using (var me = await leader.GetAsync("/api/auth/me"))
        {
            Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        }

        var (fourthId, _) = await CreateRequest(leader, await Patient(leader));
        Assert.NotEqual(Guid.Empty, fourthId);

        clock.Advance(TimeSpan.FromMinutes(16));
        using (
            var unlocked = await SendSigning(
                thirdTablet,
                "/api/signing/session/unlock",
                new { pin = "135790" }
            )
        )
        {
            Assert.Equal(HttpStatusCode.NoContent, unlocked.StatusCode);
        }
    }
}
