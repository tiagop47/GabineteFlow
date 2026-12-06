using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace GabineteFlow.Api.Integration.Tests;

public sealed partial class SigningTests
{
    [PostgresFact]
    public async Task Exit_options_stay_available_after_the_request_expires_or_is_cancelled()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var world = await CreateWorld(clock);
        using var leader = await Login(world);
        var reception = await Employee(world, leader, "Reception");
        var patient = await Patient(leader);

        // The issuer (leader) is distinct from the witness, so the dialog must offer both exits.
        var (id, secret) = await CreateRequest(leader, patient, witnessStaffMemberId: reception.Id);
        using var tablet = await OpenedTablet(world, id, secret);

        static async Task AssertIssuerOffered(HttpClient tablet)
        {
            using var options = await tablet.GetAsync("/api/signing/session/exit-options");
            Assert.Equal(HttpStatusCode.OK, options.StatusCode);
            var view = await options.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(view.GetProperty("hasDistinctIssuer").GetBoolean());
        }

        await AssertIssuerOffered(tablet);

        // Remote cancellation ends the session (401 on GET /session) but the exit options still come back.
        using (
            var cancel = await Send(leader, HttpMethod.Post, $"/api/documents/signing-requests/{id}/cancel")
        )
            Assert.Equal(HttpStatusCode.NoContent, cancel.StatusCode);
        using (var session = await tablet.GetAsync("/api/signing/session"))
            Assert.Equal(HttpStatusCode.Unauthorized, session.StatusCode);
        await AssertIssuerOffered(tablet);

        // Expiry: GET /session answers 410 and the issuer exit is still offered on reload.
        var (lateId, lateSecret) = await CreateRequest(
            leader,
            await Patient(leader),
            witnessStaffMemberId: reception.Id
        );
        using var lateTablet = await OpenedTablet(world, lateId, lateSecret);
        clock.Advance(TimeSpan.FromMinutes(31));
        using (var session = await lateTablet.GetAsync("/api/signing/session"))
            Assert.Equal(HttpStatusCode.Gone, session.StatusCode);
        using (var options = await lateTablet.GetAsync("/api/signing/session/exit-options"))
        {
            Assert.Equal(HttpStatusCode.OK, options.StatusCode);
            var view = await options.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(view.GetProperty("hasDistinctIssuer").GetBoolean());
        }

        // Without the witness/issuer split there is a single exit: the witness is the issuer here.
        var (ownId, ownSecret) = await CreateRequest(leader, await Patient(leader));
        using var ownTablet = await OpenedTablet(world, ownId, ownSecret);
        using (var options = await ownTablet.GetAsync("/api/signing/session/exit-options"))
        {
            Assert.Equal(HttpStatusCode.OK, options.StatusCode);
            var view = await options.Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(view.GetProperty("hasDistinctIssuer").GetBoolean());
        }

        // The endpoint still requires the signing session cookie.
        using (var anonymous = await Anonymous(world).GetAsync("/api/signing/session/exit-options"))
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }
}
