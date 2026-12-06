using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace GabineteFlow.Api.Integration.Tests;

public sealed partial class SigningTests
{
    [PostgresFact]
    public async Task Revocation_only_covers_the_channels_the_document_granted()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var patient = await Patient(leader);
        var smsOnly = await SignedDocument(world, leader, patient, sms: true, email: false);

        // Scopes the proof never granted are refused before anything is written.
        foreach (var scope in new[] { "PromotionalEmail", "PromotionalAll" })
        {
            using var denied = await Send(
                leader,
                HttpMethod.Post,
                $"/api/documents/{smsOnly}/revocations",
                new { scope }
            );
            Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);
        }
        var view = await leader.GetFromJsonAsync<JsonElement>($"/api/documents/{smsOnly}");
        Assert.Empty(view.GetProperty("revocations").EnumerateArray());
        var preferences = await Preferences(leader, patient);
        Assert.True(preferences.GetProperty("promotionalSmsConsent").GetBoolean());
        Assert.False(preferences.GetProperty("promotionalEmailConsent").GetBoolean());

        using (
            var revoked = await Send(
                leader,
                HttpMethod.Post,
                $"/api/documents/{smsOnly}/revocations",
                new { scope = "PromotionalSms" }
            )
        )
            Assert.Equal(HttpStatusCode.Created, revoked.StatusCode);
        preferences = await Preferences(leader, patient);
        Assert.False(preferences.GetProperty("promotionalSmsConsent").GetBoolean());
    }

    [PostgresFact]
    public async Task Revoking_an_older_proof_keeps_consent_while_a_newer_proof_grants_the_channel()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var patient = await Patient(leader);
        var older = await SignedDocument(world, leader, patient, sms: true, email: true);
        var newer = await SignedDocument(world, leader, patient, sms: true, email: true);

        using (
            var revokedOlder = await Send(
                leader,
                HttpMethod.Post,
                $"/api/documents/{older}/revocations",
                new { scope = "PromotionalSms" }
            )
        )
            Assert.Equal(HttpStatusCode.Created, revokedOlder.StatusCode);

        // The newer proof still grants SMS: revoking the older one changes nothing for the patient.
        var preferences = await Preferences(leader, patient);
        Assert.True(preferences.GetProperty("promotionalSmsConsent").GetBoolean());
        Assert.True(preferences.GetProperty("promotionalEmailConsent").GetBoolean());
        var olderView = await leader.GetFromJsonAsync<JsonElement>($"/api/documents/{older}");
        Assert.False(olderView.GetProperty("effectivePromotionalSms").GetBoolean());
        Assert.True(olderView.GetProperty("effectivePromotionalEmail").GetBoolean());
        var newerView = await leader.GetFromJsonAsync<JsonElement>($"/api/documents/{newer}");
        Assert.True(newerView.GetProperty("effectivePromotionalSms").GetBoolean());

        using (
            var revokedNewer = await Send(
                leader,
                HttpMethod.Post,
                $"/api/documents/{newer}/revocations",
                new { scope = "PromotionalSms" }
            )
        )
            Assert.Equal(HttpStatusCode.Created, revokedNewer.StatusCode);
        preferences = await Preferences(leader, patient);
        Assert.False(preferences.GetProperty("promotionalSmsConsent").GetBoolean());
        Assert.True(preferences.GetProperty("promotionalEmailConsent").GetBoolean());
    }
}
