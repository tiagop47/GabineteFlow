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

    [PostgresFact]
    public async Task Revocation_order_follows_the_patient_proof_sequence_not_the_clock()
    {
        // Frozen clock: both proofs carry the same SignedAtUtc, so only the per-patient
        // sequence can order them — equal or skewed timestamps must not reorder consent.
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var world = await CreateWorld(clock);
        using var leader = await Login(world);
        var patient = await Patient(leader);
        var older = await SignedDocument(world, leader, patient, sms: true, email: true);
        var newer = await SignedDocument(world, leader, patient, sms: true, email: true);
        await using (var scope = world.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var stamps = await db
                .SignedDocuments.Where(x => x.Id == older || x.Id == newer)
                .Select(x => x.SignedAtUtc)
                .ToListAsync();
            Assert.Single(stamps.Distinct());
        }

        using (
            var revokedOlder = await Send(
                leader,
                HttpMethod.Post,
                $"/api/documents/{older}/revocations",
                new { scope = "PromotionalSms" }
            )
        )
            Assert.Equal(HttpStatusCode.Created, revokedOlder.StatusCode);
        var preferences = await Preferences(leader, patient);
        Assert.True(preferences.GetProperty("promotionalSmsConsent").GetBoolean());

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

    [PostgresFact]
    public async Task Revocation_keeps_consent_regranted_after_the_proof_through_preferences()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var patient = await Patient(leader);
        var document = await SignedDocument(world, leader, patient, sms: true, email: false);

        // The staff path withdraws and then re-grants SMS after the proof: that stored consent
        // is newer evidence than the document, so revoking the document must not switch it off.
        var stored = await Preferences(leader, patient);
        var version = stored.GetProperty("version").GetInt32();
        foreach (var sms in new[] { false, true })
        {
            using var put = await Send(
                leader,
                HttpMethod.Put,
                $"/api/patients/{patient}/communication-preferences",
                new
                {
                    transactionalSmsAllowed = stored.GetProperty("transactionalSmsAllowed").GetBoolean(),
                    transactionalEmailAllowed = stored.GetProperty("transactionalEmailAllowed").GetBoolean(),
                    promotionalSmsConsent = sms,
                    promotionalEmailConsent = stored.GetProperty("promotionalEmailConsent").GetBoolean(),
                    version,
                }
            );
            Assert.Equal(HttpStatusCode.OK, put.StatusCode);
            stored = await put.Content.ReadFromJsonAsync<JsonElement>();
            version = stored.GetProperty("version").GetInt32();
        }

        using (
            var revoked = await Send(
                leader,
                HttpMethod.Post,
                $"/api/documents/{document}/revocations",
                new { scope = "PromotionalSms" }
            )
        )
            Assert.Equal(HttpStatusCode.Created, revoked.StatusCode);
        var preferences = await Preferences(leader, patient);
        Assert.True(preferences.GetProperty("promotionalSmsConsent").GetBoolean());
    }

    [PostgresFact]
    public async Task Revocation_without_effect_keeps_the_preferences_version()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var patient = await Patient(leader);
        var older = await SignedDocument(world, leader, patient, sms: true, email: true);
        await SignedDocument(world, leader, patient, sms: true, email: true);

        // Revoking the older proof changes nothing: the newer proof still grants both channels,
        // so the stored preferences — version, timestamps and author — must stay exactly as they were.
        var before = await Preferences(leader, patient);
        using (
            var revoked = await Send(
                leader,
                HttpMethod.Post,
                $"/api/documents/{older}/revocations",
                new { scope = "PromotionalAll" }
            )
        )
            Assert.Equal(HttpStatusCode.Created, revoked.StatusCode);
        var after = await Preferences(leader, patient);
        Assert.Equal(before.GetProperty("version").GetInt32(), after.GetProperty("version").GetInt32());
        Assert.Equal(
            before.GetProperty("updatedAt").GetString(),
            after.GetProperty("updatedAt").GetString()
        );
        Assert.Equal(
            before.GetProperty("updatedBy").GetString(),
            after.GetProperty("updatedBy").GetString()
        );
        Assert.True(after.GetProperty("promotionalSmsConsent").GetBoolean());
        Assert.True(after.GetProperty("promotionalEmailConsent").GetBoolean());
    }

    // ------------------------------------------------------------ idempotent revocation

    [PostgresFact]
    public async Task Revoking_an_already_recorded_event_replays_it_without_revalidating_the_scope()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var patient = await Patient(leader);
        var document = await SignedDocument(world, leader, patient, sms: true, email: false);

        Guid recorded;
        using (
            var first = await Send(
                leader,
                HttpMethod.Post,
                $"/api/documents/{document}/revocations",
                new { scope = "PromotionalSms" }
            )
        )
        {
            Assert.Equal(HttpStatusCode.Created, first.StatusCode);
            recorded = (await first.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("id")
                .GetGuid();
        }

        // Repeating the same recorded event replays it (200) instead of re-validating
        // the scope or touching the preferences again: the stored revocation decides.
        using (
            var replay = await Send(
                leader,
                HttpMethod.Post,
                $"/api/documents/{document}/revocations",
                new { scope = "PromotionalSms" }
            )
        )
        {
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            Assert.Equal(
                recorded,
                (await replay.Content.ReadFromJsonAsync<JsonElement>())
                    .GetProperty("id")
                    .GetGuid()
            );
        }
        var preferences = await Preferences(leader, patient);
        Assert.False(preferences.GetProperty("promotionalSmsConsent").GetBoolean());
    }
}
