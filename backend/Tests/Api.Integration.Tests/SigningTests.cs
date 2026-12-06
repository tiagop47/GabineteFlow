using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

// Tablet signatures, slice A (RGPD/marketing consent). Synthetic people only; no SMS or XD involved.
public sealed class SigningTests : IAsyncLifetime
{
    private readonly PostgresFixture fixture = new();

    public Task InitializeAsync() => fixture.InitializeAsync();

    public Task DisposeAsync() => fixture.DisposeAsync();

    private static readonly int[][][] Strokes =
    [
        [
            [10, 10],
            [200, 220],
            [400, 260],
        ],
        [
            [500, 100],
            [520, 300],
        ],
    ];

    [PostgresFact]
    public async Task Create_returns_the_secret_once_and_the_secret_opens_a_single_session()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var patient = await Patient(leader);
        var (id, secret) = await CreateRequest(leader, patient);
        Assert.Equal(43, secret.Length);

        var view = await leader.GetFromJsonAsync<JsonElement>($"/api/documents/signing-requests/{id}");
        Assert.False(view.TryGetProperty("accessSecret", out _));
        Assert.Equal("Pending", view.GetProperty("status").GetString());

        using var intruder = Anonymous(world);
        using (var wrong = await Open(intruder, id, secret[..^1] + (secret[^1] == 'A' ? 'B' : 'A')))
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        using (var unknown = await Open(intruder, Guid.NewGuid(), secret))
            Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);

        using var tablet = Anonymous(world);
        using (var opened = await Open(tablet, id, secret))
            Assert.Equal(HttpStatusCode.NoContent, opened.StatusCode);
        using (var reused = await Open(intruder, id, secret))
            Assert.Equal(HttpStatusCode.Unauthorized, reused.StatusCode);
        using var session = await tablet.GetAsync("/api/signing/session");
        Assert.Equal(HttpStatusCode.OK, session.StatusCode);
        Assert.Contains("no-store", session.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task An_authenticated_team_session_is_not_a_signing_session()
    {
        using var factory = new ControllerTests.ControllerFactory();
        using var staff = factory.Client();
        using (var read = await staff.GetAsync("/api/signing/session"))
            Assert.Equal(HttpStatusCode.Unauthorized, read.StatusCode);
        foreach (var path in new[] { "preview", "sign", "unlock" })
        {
            using var write = await Send(staff, HttpMethod.Post, $"/api/signing/session/{path}", new { });
            Assert.Equal(HttpStatusCode.Unauthorized, write.StatusCode);
        }
        using (var copy = await staff.GetAsync("/api/signing/session/copy"))
            Assert.Equal(HttpStatusCode.Unauthorized, copy.StatusCode);
        factory.Repository.VerifyNoOtherCalls();
    }

    [PostgresFact]
    public async Task Team_cookie_cannot_use_the_signing_api_and_the_signing_cookie_cannot_use_the_team_api()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var patient = await Patient(leader);
        var (id, secret) = await CreateRequest(leader, patient);

        using (var staffOnSigning = await leader.GetAsync("/api/signing/session"))
            Assert.Equal(HttpStatusCode.Unauthorized, staffOnSigning.StatusCode);
        using (
            var staffSigns = await Send(
                leader,
                HttpMethod.Post,
                "/api/signing/session/preview",
                Choices(true, false)
            )
        )
            Assert.Equal(HttpStatusCode.Unauthorized, staffSigns.StatusCode);

        using var tablet = await OpenedTablet(world, id, secret);
        tablet.DefaultRequestHeaders.Add("X-Establishment-Id", world.Clinic.ToString());
        foreach (
            var path in new[]
            {
                $"/api/patients/{patient}",
                $"/api/documents/signing-requests?patientId={patient}",
            }
        )
        {
            using var response = await tablet.GetAsync(path);
            Assert.Equal(HttpStatusCode.Locked, response.StatusCode);
        }
    }

    [PostgresFact]
    public async Task Preview_changes_the_hash_without_writing_consent_or_proof()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var patient = await Patient(leader);
        var (id, secret) = await CreateRequest(leader, patient);
        using var tablet = await OpenedTablet(world, id, secret);
        var session = await tablet.GetFromJsonAsync<JsonElement>("/api/signing/session");
        var initial = session.GetProperty("renderedSha256").GetString();
        Assert.Contains("[ ]", session.GetProperty("renderedText").GetString());

        var sms = await Preview(tablet, true, false);
        var both = await Preview(tablet, true, true);
        Assert.NotEqual(initial, sms.GetProperty("renderedSha256").GetString());
        Assert.NotEqual(
            sms.GetProperty("renderedSha256").GetString(),
            both.GetProperty("renderedSha256").GetString()
        );
        Assert.Equal(
            initial,
            (await Preview(tablet, false, false)).GetProperty("renderedSha256").GetString()
        );
        Assert.Equal(
            Sha256(sms.GetProperty("renderedText").GetString()!),
            sms.GetProperty("renderedSha256").GetString()
        );

        var preferences = await Preferences(leader, patient);
        Assert.False(preferences.GetProperty("promotionalSmsConsent").GetBoolean());
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.False(await db.SignedDocuments.AnyAsync(x => x.PatientId == patient));
    }

    [PostgresFact]
    public async Task Signing_writes_proof_consent_per_channel_and_audit_together_and_replays_safely()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var patient = await Patient(leader);
        var (id, secret) = await CreateRequest(leader, patient);
        using var tablet = await OpenedTablet(world, id, secret);
        var hash = (await Preview(tablet, true, false)).GetProperty("renderedSha256").GetString()!;

        var body = SignBody(true, false, hash);
        using var signed = await SendSigning(tablet, "/api/signing/session/sign", body);
        Assert.Equal(HttpStatusCode.Created, signed.StatusCode);
        var receipt = await signed.Content.ReadFromJsonAsync<JsonElement>();
        var documentId = receipt.GetProperty("signedDocumentId").GetGuid();
        Assert.Equal(hash, receipt.GetProperty("documentSha256").GetString());

        using (var replay = await SendSigning(tablet, "/api/signing/session/sign", body))
        {
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            Assert.Equal(
                documentId,
                (await replay.Content.ReadFromJsonAsync<JsonElement>())
                    .GetProperty("signedDocumentId")
                    .GetGuid()
            );
        }
        using (
            var different = await SendSigning(
                tablet,
                "/api/signing/session/sign",
                SignBody(true, false, hash, "Outro Nome")
            )
        )
            Assert.Equal(HttpStatusCode.Conflict, different.StatusCode);

        var copy = await tablet.GetFromJsonAsync<JsonElement>("/api/signing/session/copy");
        Assert.Equal(documentId, copy.GetProperty("signedDocumentId").GetGuid());
        Assert.Equal(hash, Sha256(copy.GetProperty("documentText").GetString()!));
        Assert.Equal("Unit A", copy.GetProperty("clinicName").GetString());
        Assert.Equal("Cliente Ficticio", copy.GetProperty("signerName").GetString());
        Assert.Equal(2, copy.GetProperty("strokes").GetArrayLength());
        Assert.True(copy.GetProperty("options").GetProperty("promotionalSms").GetBoolean());

        var preferences = await Preferences(leader, patient);
        Assert.True(preferences.GetProperty("promotionalSmsConsent").GetBoolean());
        Assert.False(preferences.GetProperty("promotionalEmailConsent").GetBoolean());
        Assert.True(preferences.GetProperty("transactionalSmsAllowed").GetBoolean());
        Assert.True(preferences.GetProperty("birthdaySmsAllowed").GetBoolean());

        await using var scope = world.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(1, await db.SignedDocuments.CountAsync(x => x.PatientId == patient));
        Assert.Equal(
            SigningRequestStatus.Signed,
            await db.SigningRequests.Where(x => x.Id == id).Select(x => x.Status).SingleAsync()
        );
        var actor = $"patient:{patient:N}";
        Assert.True(
            await db.AuditEntries.AnyAsync(x => x.Action == "SignedDocument.Signed" && x.ActorId == actor)
        );
        Assert.True(
            await db.AuditEntries.AnyAsync(x =>
                x.Action == "Patient.PromotionalSmsConsent.Granted"
                && x.ActorId == actor
                && x.ResourceId == patient
            )
        );
        Assert.False(
            await db.AuditEntries.AnyAsync(x => x.Action.StartsWith("Patient.PromotionalEmailConsent"))
        );
    }

    [PostgresFact]
    public async Task Tampered_hash_and_invalid_strokes_are_refused_without_writes()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var patient = await Patient(leader);
        var (id, secret) = await CreateRequest(leader, patient);
        using var tablet = await OpenedTablet(world, id, secret);
        var hashWithoutConsent = (await Preview(tablet, false, false))
            .GetProperty("renderedSha256")
            .GetString()!;

        // The client saw "no", the submission says "yes": the server render no longer matches.
        using (
            var tampered = await SendSigning(
                tablet,
                "/api/signing/session/sign",
                SignBody(true, false, hashWithoutConsent)
            )
        )
            Assert.Equal(HttpStatusCode.Conflict, tampered.StatusCode);

        var invalidBodies = new object[]
        {
            new
            {
                options = new { promotionalSms = false, promotionalEmail = false },
                signerName = "Cliente",
                strokes = new[] { new[] { new[] { 1.5, 2.0 }, new[] { 3.0, 4.0 } } },
                expectedRenderedSha256 = hashWithoutConsent,
            },
            SignBody(
                false,
                false,
                hashWithoutConsent,
                strokes:
                [
                    [
                        [0, 5000],
                        [1, 1],
                    ],
                ]
            ),
            SignBody(
                false,
                false,
                hashWithoutConsent,
                strokes: Enumerable
                    .Range(0, 7)
                    .Select(_ => new[] { new[] { 1, 1 }, new[] { 2, 2 } })
                    .ToArray()
            ),
            SignBody(
                false,
                false,
                hashWithoutConsent,
                strokes:
                [
                    [
                        [1, 1, 1],
                        [2, 2],
                    ],
                ]
            ),
            SignBody(false, false, hashWithoutConsent, name: " "),
            new
            {
                options = new { promotionalSms = (bool?)null, promotionalEmail = false },
                signerName = "Cliente",
                strokes = Strokes,
                expectedRenderedSha256 = hashWithoutConsent,
            },
        };
        foreach (var body in invalidBodies)
        {
            using var response = await SendSigning(tablet, "/api/signing/session/sign", body);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        await using var scope = world.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.False(await db.SignedDocuments.AnyAsync(x => x.PatientId == patient));
        Assert.Equal(
            SigningRequestStatus.Pending,
            await db.SigningRequests.Where(x => x.Id == id).Select(x => x.Status).SingleAsync()
        );
        Assert.False((await Preferences(leader, patient)).GetProperty("promotionalSmsConsent").GetBoolean());
    }

    [PostgresFact]
    public async Task Concurrent_double_sign_records_a_single_proof()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var patient = await Patient(leader);
        var (id, secret) = await CreateRequest(leader, patient);
        using var tablet = await OpenedTablet(world, id, secret);
        var hash = (await Preview(tablet, false, true)).GetProperty("renderedSha256").GetString()!;
        var body = SignBody(false, true, hash);
        var responses = await Task.WhenAll(
            Enumerable.Range(0, 4).Select(_ => SendSigning(tablet, "/api/signing/session/sign", body))
        );
        Assert.Equal(1, responses.Count(x => x.StatusCode == HttpStatusCode.Created));
        Assert.All(
            responses,
            x => Assert.Contains(x.StatusCode, new[] { HttpStatusCode.Created, HttpStatusCode.OK })
        );
        foreach (var response in responses)
            response.Dispose();
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(1, await db.SignedDocuments.CountAsync(x => x.SigningRequestId == id));
    }

    [PostgresFact]
    public async Task Expired_request_answers_410_and_cancelled_answers_409()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var patient = await Patient(leader);
        var (expiredId, expiredSecret) = await CreateRequest(leader, patient);
        await using (var scope = world.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db
                .SigningRequests.Where(x => x.Id == expiredId)
                .ExecuteUpdateAsync(x =>
                    x.SetProperty(r => r.ExpiresAtUtc, DateTimeOffset.UtcNow.AddMinutes(-1))
                );
        }
        using (var expired = await Open(Anonymous(world), expiredId, expiredSecret))
            Assert.Equal(HttpStatusCode.Gone, expired.StatusCode);

        // Opening a cancelled request before redemption answers 409.
        var (cancelledId, cancelledSecret) = await CreateRequest(leader, patient);
        using (
            var cancelBeforeOpen = await Send(
                leader,
                HttpMethod.Post,
                $"/api/documents/signing-requests/{cancelledId}/cancel"
            )
        )
            Assert.Equal(HttpStatusCode.NoContent, cancelBeforeOpen.StatusCode);
        using (var openCancelled = await Open(Anonymous(world), cancelledId, cancelledSecret))
            Assert.Equal(HttpStatusCode.Conflict, openCancelled.StatusCode);

        // Cancelling an already-opened session ends it (401 on session endpoints; 409 on repeated cancel).
        var (id, secret) = await CreateRequest(leader, patient);
        using var tablet = await OpenedTablet(world, id, secret);
        var hash = (await Preview(tablet, false, false)).GetProperty("renderedSha256").GetString()!;
        using (
            var cancel = await Send(leader, HttpMethod.Post, $"/api/documents/signing-requests/{id}/cancel")
        )
            Assert.Equal(HttpStatusCode.NoContent, cancel.StatusCode);
        using (
            var again = await Send(leader, HttpMethod.Post, $"/api/documents/signing-requests/{id}/cancel")
        )
            Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        using (
            var sign = await SendSigning(tablet, "/api/signing/session/sign", SignBody(false, false, hash))
        )
            Assert.Equal(HttpStatusCode.Unauthorized, sign.StatusCode);
        using (var session = await tablet.GetAsync("/api/signing/session"))
            Assert.Equal(HttpStatusCode.Unauthorized, session.StatusCode);

        // A session whose request then expires answers 410.
        var (lateId, lateSecret) = await CreateRequest(leader, patient);
        using var late = await OpenedTablet(world, lateId, lateSecret);
        await using (var scope = world.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db
                .SigningRequests.Where(x => x.Id == lateId)
                .ExecuteUpdateAsync(x =>
                    x.SetProperty(r => r.ExpiresAtUtc, DateTimeOffset.UtcNow.AddMinutes(-1))
                );
        }
        using (
            var lateSign = await SendSigning(late, "/api/signing/session/sign", SignBody(false, false, hash))
        )
            Assert.Equal(HttpStatusCode.Gone, lateSign.StatusCode);
    }

    [PostgresFact]
    public async Task Scope_and_roles_other_workspace_404_practitioner_403_reception_cannot_read_proof()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var patient = await Patient(leader);
        var reception = await Employee(world, leader, "Reception");
        var practitioner = await Employee(world, leader, "Practitioner");

        using var receptionClient = await Login(world, reception.Username);
        var (id, secret) = await CreateRequest(receptionClient, patient);
        using (
            var list = await receptionClient.GetAsync($"/api/documents/signing-requests?patientId={patient}")
        )
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);

        using var practitionerClient = await Login(world, practitioner.Username);
        using (
            var denied = await Send(
                practitionerClient,
                HttpMethod.Post,
                "/api/documents/signing-requests",
                new { patientId = patient }
            )
        )
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using (var deniedRead = await practitionerClient.GetAsync($"/api/documents/signing-requests/{id}"))
            Assert.Equal(HttpStatusCode.Forbidden, deniedRead.StatusCode);

        using var otherWorkspace = await Login(world, clinic: world.SecondClinic);
        using (var hidden = await otherWorkspace.GetAsync($"/api/documents/signing-requests/{id}"))
            Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        using (
            var hiddenCancel = await Send(
                otherWorkspace,
                HttpMethod.Post,
                $"/api/documents/signing-requests/{id}/cancel"
            )
        )
            Assert.Equal(HttpStatusCode.NotFound, hiddenCancel.StatusCode);

        using var tablet = await OpenedTablet(world, id, secret);
        var hash = (await Preview(tablet, true, true)).GetProperty("renderedSha256").GetString()!;
        using var signed = await SendSigning(tablet, "/api/signing/session/sign", SignBody(true, true, hash));
        var documentId = (await signed.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("signedDocumentId")
            .GetGuid();

        foreach (var path in new[] { $"/api/documents/{documentId}", $"/api/documents/{documentId}/copy" })
        {
            using var receptionRead = await receptionClient.GetAsync(path);
            Assert.Equal(HttpStatusCode.Forbidden, receptionRead.StatusCode);
            using var leaderRead = await leader.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, leaderRead.StatusCode);
            using var otherRead = await otherWorkspace.GetAsync(path);
            Assert.Equal(HttpStatusCode.NotFound, otherRead.StatusCode);
        }
        var status = await receptionClient.GetFromJsonAsync<JsonElement>(
            $"/api/documents/signing-requests/{id}"
        );
        Assert.Equal("Signed", status.GetProperty("status").GetString());
        Assert.False(status.TryGetProperty("signerName", out _));
    }

    [PostgresFact]
    public async Task Wrong_pin_is_refused_and_locks_after_five_attempts_and_unlock_never_opens_the_team_api()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var leaderMember = await LeaderMember(leader);
        var reception = await Employee(world, leader, "Reception");
        using var receptionClient = await Login(world, reception.Username);
        using (
            var ownPin = await Send(
                receptionClient,
                HttpMethod.Put,
                $"/api/team/members/{reception.Id}/pin",
                new { pin = "2468" }
            )
        )
            Assert.Equal(HttpStatusCode.NoContent, ownPin.StatusCode);
        using (
            var othersPin = await Send(
                receptionClient,
                HttpMethod.Put,
                $"/api/team/members/{leaderMember}/pin",
                new { pin = "1357" }
            )
        )
            Assert.Equal(HttpStatusCode.Forbidden, othersPin.StatusCode);
        using (
            var leaderPin = await Send(
                leader,
                HttpMethod.Put,
                $"/api/team/members/{leaderMember}/pin",
                new { pin = "135790" }
            )
        )
            Assert.Equal(HttpStatusCode.NoContent, leaderPin.StatusCode);
        using (
            var shortPin = await Send(
                leader,
                HttpMethod.Put,
                $"/api/team/members/{leaderMember}/pin",
                new { pin = "12" }
            )
        )
            Assert.Equal(HttpStatusCode.BadRequest, shortPin.StatusCode);

        var patient = await Patient(leader);
        var (id, secret) = await CreateRequest(receptionClient, patient);
        using var tablet = await OpenedTablet(world, id, secret);
        for (var attempt = 0; attempt < 5; attempt++)
        {
            using var wrong = await SendSigning(tablet, "/api/signing/session/unlock", new { pin = "0000" });
            Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
        }
        // Locked: even the right PIN of this member is refused for 15 minutes.
        using (var locked = await SendSigning(tablet, "/api/signing/session/unlock", new { pin = "2468" }))
            Assert.Equal(HttpStatusCode.Forbidden, locked.StatusCode);
        using (var stillOpen = await tablet.GetAsync("/api/signing/session"))
            Assert.Equal(HttpStatusCode.OK, stillOpen.StatusCode);

        using (
            var unlocked = await SendSigning(
                tablet,
                "/api/signing/session/unlock",
                new { staffMemberId = leaderMember, pin = "135790" }
            )
        )
            Assert.Equal(HttpStatusCode.NoContent, unlocked.StatusCode);
        using (var ended = await tablet.GetAsync("/api/signing/session"))
            Assert.Equal(HttpStatusCode.Unauthorized, ended.StatusCode);
        tablet.DefaultRequestHeaders.Add("X-Establishment-Id", world.Clinic.ToString());
        using (var team = await tablet.GetAsync($"/api/patients/{patient}"))
            Assert.Equal(HttpStatusCode.Unauthorized, team.StatusCode);
        var request = await leader.GetFromJsonAsync<JsonElement>($"/api/documents/signing-requests/{id}");
        Assert.Equal("Cancelled", request.GetProperty("status").GetString());
        Assert.Equal("Unlocked", request.GetProperty("statusReason").GetString());
    }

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
            Assert.Equal(HttpStatusCode.NoContent, pin.StatusCode);
        var patient = await Patient(leader);
        var (id, secret) = await CreateRequest(leader, patient);

        // Same browser: the team cookie is still there when the client takes the tablet.
        using (var opened = await Open(leader, id, secret))
            Assert.Equal(HttpStatusCode.NoContent, opened.StatusCode);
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
            Assert.Equal(HttpStatusCode.Locked, write.StatusCode);
        using (var signing = await leader.GetAsync("/api/signing/session"))
            Assert.Equal(HttpStatusCode.OK, signing.StatusCode);

        using (var wrong = await SendSigning(leader, "/api/signing/session/unlock", new { pin = "0000" }))
            Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
        using (var still = await leader.GetAsync($"/api/patients/{patient}"))
            Assert.Equal(HttpStatusCode.Locked, still.StatusCode);

        using (
            var unlocked = await SendSigning(leader, "/api/signing/session/unlock", new { pin = "135790" })
        )
            Assert.Equal(HttpStatusCode.NoContent, unlocked.StatusCode);
        using (var back = await leader.GetAsync($"/api/patients/{patient}"))
            Assert.Equal(HttpStatusCode.OK, back.StatusCode);
        using (var ended = await leader.GetAsync("/api/signing/session"))
            Assert.Equal(HttpStatusCode.Unauthorized, ended.StatusCode);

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
            Assert.Equal(HttpStatusCode.NoContent, pin.StatusCode);
        var patient = await Patient(leader);
        var (id, secret) = await CreateRequest(leader, patient);
        using var tablet = await Login(world);
        using (var opened = await Open(tablet, id, secret))
            Assert.Equal(HttpStatusCode.NoContent, opened.StatusCode);

        using (
            var cancel = await Send(leader, HttpMethod.Post, $"/api/documents/signing-requests/{id}/cancel")
        )
            Assert.Equal(HttpStatusCode.NoContent, cancel.StatusCode);
        using (var gone = await tablet.GetAsync("/api/signing/session"))
            Assert.Equal(HttpStatusCode.Unauthorized, gone.StatusCode);
        using (var locked = await tablet.GetAsync($"/api/patients/{patient}"))
            Assert.Equal(HttpStatusCode.Locked, locked.StatusCode);

        using (
            var unlocked = await SendSigning(tablet, "/api/signing/session/unlock", new { pin = "135790" })
        )
            Assert.Equal(HttpStatusCode.NoContent, unlocked.StatusCode);
        using (var back = await tablet.GetAsync($"/api/patients/{patient}"))
            Assert.Equal(HttpStatusCode.OK, back.StatusCode);
        var request = await leader.GetFromJsonAsync<JsonElement>($"/api/documents/signing-requests/{id}");
        Assert.Equal("Cancelled", request.GetProperty("status").GetString());
        Assert.Equal("Cancelled", request.GetProperty("statusReason").GetString());
    }

    [PostgresFact]
    public async Task Revocation_is_a_new_event_that_updates_consent_and_keeps_the_proof_and_export_includes_it()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var reception = await Employee(world, leader, "Reception");
        using var receptionClient = await Login(world, reception.Username);
        var patient = await Patient(leader);
        var documentId = await SignedDocument(world, leader, patient, sms: true, email: true);

        using (
            var denied = await Send(
                receptionClient,
                HttpMethod.Post,
                $"/api/documents/{documentId}/revocations",
                new { scope = "PromotionalSms" }
            )
        )
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using (
            var revoked = await Send(
                leader,
                HttpMethod.Post,
                $"/api/documents/{documentId}/revocations",
                new { scope = "PromotionalSms" }
            )
        )
            Assert.Equal(HttpStatusCode.Created, revoked.StatusCode);
        using (
            var repeated = await Send(
                leader,
                HttpMethod.Post,
                $"/api/documents/{documentId}/revocations",
                new { scope = "PromotionalSms" }
            )
        )
            Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);

        var preferences = await Preferences(leader, patient);
        Assert.False(preferences.GetProperty("promotionalSmsConsent").GetBoolean());
        Assert.True(preferences.GetProperty("promotionalEmailConsent").GetBoolean());
        var view = await leader.GetFromJsonAsync<JsonElement>($"/api/documents/{documentId}");
        Assert.False(view.GetProperty("effectivePromotionalSms").GetBoolean());
        Assert.True(view.GetProperty("effectivePromotionalEmail").GetBoolean());
        Assert.True(view.GetProperty("options").GetProperty("promotionalSms").GetBoolean());
        Assert.Single(view.GetProperty("revocations").EnumerateArray());

        var export = await leader.GetFromJsonAsync<JsonElement>($"/api/patients/{patient}/export");
        var exported = Assert.Single(export.GetProperty("signedDocuments").EnumerateArray());
        Assert.Equal(documentId, exported.GetProperty("copy").GetProperty("signedDocumentId").GetGuid());
        Assert.Single(exported.GetProperty("revocations").EnumerateArray());
    }

    [PostgresFact]
    public async Task Anonymization_cancels_the_pending_request_and_keeps_signed_proofs()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var patient = await Patient(leader);
        var documentId = await SignedDocument(world, leader, patient, sms: true, email: false);
        var (id, secret) = await CreateRequest(leader, patient);
        using var tablet = await OpenedTablet(world, id, secret);

        var record = await leader.GetFromJsonAsync<JsonElement>($"/api/patients/{patient}");
        using (
            var anonymized = await Send(
                leader,
                HttpMethod.Post,
                $"/api/patients/{patient}/anonymize",
                new
                {
                    confirmName = record.GetProperty("name").GetString(),
                    version = record.GetProperty("version").GetInt32(),
                }
            )
        )
            Assert.Equal(HttpStatusCode.NoContent, anonymized.StatusCode);

        using (var session = await tablet.GetAsync("/api/signing/session"))
            Assert.Equal(HttpStatusCode.Unauthorized, session.StatusCode);
        var request = await leader.GetFromJsonAsync<JsonElement>($"/api/documents/signing-requests/{id}");
        Assert.Equal("Cancelled", request.GetProperty("status").GetString());
        Assert.Equal("Anonymized", request.GetProperty("statusReason").GetString());
        using (var proof = await leader.GetAsync($"/api/documents/{documentId}/copy"))
            Assert.Equal(HttpStatusCode.OK, proof.StatusCode);
        using (
            var again = await Send(
                leader,
                HttpMethod.Post,
                "/api/documents/signing-requests",
                new { patientId = patient }
            )
        )
            Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [PostgresFact]
    public async Task Archived_patient_makes_session_reads_answer_like_sign()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var patient = await Patient(leader);
        var (id, secret) = await CreateRequest(leader, patient);
        using var tablet = await OpenedTablet(world, id, secret);

        await Archive(leader, patient);

        // Pending reads revalidate the patient like SignAsync: 409 PatientInactive.
        using (var session = await tablet.GetAsync("/api/signing/session"))
            Assert.Equal(HttpStatusCode.Conflict, session.StatusCode);
        using (var preview = await SendSigning(tablet, "/api/signing/session/preview", Choices(false, false)))
            Assert.Equal(HttpStatusCode.Conflict, preview.StatusCode);
        using (
            var sign = await SendSigning(
                tablet,
                "/api/signing/session/sign",
                SignBody(false, false, new string('a', 64))
            )
        )
            Assert.Equal(HttpStatusCode.Conflict, sign.StatusCode);

        // The signed copy read revalidates too.
        var signedPatient = await Patient(leader);
        var (signedId, signedSecret) = await CreateRequest(leader, signedPatient);
        using var signedTablet = await OpenedTablet(world, signedId, signedSecret);
        var hash = (await Preview(signedTablet, false, false)).GetProperty("renderedSha256").GetString()!;
        using (
            var signed = await SendSigning(
                signedTablet,
                "/api/signing/session/sign",
                SignBody(false, false, hash)
            )
        )
            Assert.Equal(HttpStatusCode.Created, signed.StatusCode);
        await Archive(leader, signedPatient);

        using (var copy = await signedTablet.GetAsync("/api/signing/session/copy"))
            Assert.Equal(HttpStatusCode.Conflict, copy.StatusCode);
        using (var session = await signedTablet.GetAsync("/api/signing/session"))
            Assert.Equal(HttpStatusCode.Conflict, session.StatusCode);
    }

    [PostgresFact]
    public async Task An_identical_replay_after_signing_still_revalidates_patient_and_module()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var patient = await Patient(leader);
        var (id, secret) = await CreateRequest(leader, patient);
        using var tablet = await OpenedTablet(world, id, secret);
        var hash = (await Preview(tablet, false, false)).GetProperty("renderedSha256").GetString()!;
        var body = SignBody(false, false, hash);
        using (var signed = await SendSigning(tablet, "/api/signing/session/sign", body))
            Assert.Equal(HttpStatusCode.Created, signed.StatusCode);

        await Archive(leader, patient);

        // The replay is a session call like any other: archived patient answers 409, not the stored receipt.
        using var replay = await SendSigning(tablet, "/api/signing/session/sign", body);
        Assert.Equal(HttpStatusCode.Conflict, replay.StatusCode);
        Assert.Contains("PatientInactive", await replay.Content.ReadAsStringAsync());
    }

    [PostgresFact]
    public async Task Session_reads_answer_403_with_module_not_licensed_code_when_core_is_unlicensed()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var patient = await Patient(leader);
        var (id, secret) = await CreateRequest(leader, patient);
        using var tablet = await OpenedTablet(world, id, secret);

        await using (
            var admin = new AdminDbContext(
                new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
            )
        )
        {
            var core = await admin.SubscriptionModules.SingleAsync(x => x.ModuleCode == "Core");
            core.Deactivate();
            await admin.SaveChangesAsync();
        }

        using var session = await tablet.GetAsync("/api/signing/session");
        Assert.Equal(HttpStatusCode.Forbidden, session.StatusCode);
        var problem = await session.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("ModuleNotLicensed", problem.GetProperty("code").GetString());
    }

    [PostgresFact]
    public async Task Signing_is_refused_when_the_witness_lost_access_to_the_workspace()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var reception = await Employee(world, leader, "Reception");
        var patient = await Patient(leader);

        // The leader keeps a usable exit PIN and asks the reception member to witness the request.
        var me = await leader.GetFromJsonAsync<JsonElement>("/api/auth/me");
        var leaderStaffId = me.GetProperty("staffMemberId").GetGuid();
        if (!me.GetProperty("hasSigningPin").GetBoolean())
        {
            using var setPin = await Send(
                leader,
                HttpMethod.Put,
                $"/api/team/members/{leaderStaffId}/pin",
                new { pin = "135790" }
            );
            Assert.Equal(HttpStatusCode.NoContent, setPin.StatusCode);
        }
        using var created = await Send(
            leader,
            HttpMethod.Post,
            "/api/documents/signing-requests",
            new { patientId = patient, witnessStaffMemberId = reception.Id }
        );
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = body.GetProperty("requestId").GetGuid();
        var secret = body.GetProperty("accessSecret").GetString()!;

        var members = await leader.GetFromJsonAsync<PagedResult<TeamMemberView>>("/api/team/members");
        var witnessUserId = members!.Items.Single(x => x.Id == reception.Id).UserId;
        await using (
            var admin = new AdminDbContext(
                new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
            )
        )
        {
            var accesses = await admin
                .EstablishmentAccesses.Where(x =>
                    x.EstablishmentId == world.Clinic && x.UserId == witnessUserId
                )
                .ToListAsync();
            foreach (var access in accesses)
                access.Revoke();
            await admin.SaveChangesAsync();
        }

        using var tablet = await OpenedTablet(world, id, secret);
        var hash = (await Preview(tablet, false, false)).GetProperty("renderedSha256").GetString()!;
        using var signed = await SendSigning(
            tablet,
            "/api/signing/session/sign",
            SignBody(false, false, hash)
        );
        Assert.Equal(HttpStatusCode.Conflict, signed.StatusCode);
        Assert.Contains("WitnessInactive", await signed.Content.ReadAsStringAsync());
    }

    [PostgresFact]
    public async Task Leader_publishes_a_new_revision_and_signed_proofs_keep_the_exact_previous_text()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var templates = await leader.GetFromJsonAsync<JsonElement[]>(
            "/api/documents/templates?kind=RgpdMarketingConsent"
        );
        var first = Assert.Single(templates!);
        Assert.Equal(1, first.GetProperty("revision").GetInt32());
        var patient = await Patient(leader);
        var documentId = await SignedDocument(world, leader, patient, sms: false, email: false);
        var before = await leader.GetFromJsonAsync<JsonElement>($"/api/documents/{documentId}/copy");

        var reception = await Employee(world, leader, "Reception");
        using var receptionClient = await Login(world, reception.Username);
        var body = new
        {
            title = "Consentimento revisto",
            bodyText = "Texto revisto ficticio.",
            options = new[]
            {
                new { key = "promotionalEmail", label = "Email promocional" },
                new { key = "promotionalSms", label = "SMS promocional" },
            },
        };
        using (
            var denied = await Send(
                receptionClient,
                HttpMethod.Post,
                "/api/documents/templates/rgpd-marketing/versions",
                body
            )
        )
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using (
            var published = await Send(
                leader,
                HttpMethod.Post,
                "/api/documents/templates/rgpd-marketing/versions",
                body
            )
        )
            Assert.Equal(HttpStatusCode.Created, published.StatusCode);
        var current = Assert.Single(
            (await leader.GetFromJsonAsync<JsonElement[]>("/api/documents/templates"))!
        );
        Assert.Equal(2, current.GetProperty("revision").GetInt32());

        var after = await leader.GetFromJsonAsync<JsonElement>($"/api/documents/{documentId}/copy");
        Assert.Equal(
            before.GetProperty("documentText").GetString(),
            after.GetProperty("documentText").GetString()
        );
        Assert.Equal(1, after.GetProperty("templateRevision").GetInt32());
    }

    // ---------------------------------------------------------------- helpers

    private async Task<Guid> SignedDocument(
        World world,
        HttpClient leader,
        Guid patient,
        bool sms,
        bool email
    )
    {
        var (id, secret) = await CreateRequest(leader, patient);
        using var tablet = await OpenedTablet(world, id, secret);
        var hash = (await Preview(tablet, sms, email)).GetProperty("renderedSha256").GetString()!;
        using var signed = await SendSigning(tablet, "/api/signing/session/sign", SignBody(sms, email, hash));
        Assert.Equal(HttpStatusCode.Created, signed.StatusCode);
        return (await signed.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("signedDocumentId")
            .GetGuid();
    }

    private static object Choices(bool sms, bool email) =>
        new { options = new { promotionalSms = sms, promotionalEmail = email } };

    private static object SignBody(
        bool sms,
        bool email,
        string hash,
        string name = "Cliente Ficticio",
        int[][][]? strokes = null
    ) =>
        new
        {
            options = new { promotionalSms = sms, promotionalEmail = email },
            signerName = name,
            strokes = strokes ?? Strokes,
            expectedRenderedSha256 = hash,
            rendererVersion = 1,
        };

    private static string Sha256(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static async Task<JsonElement> Preview(HttpClient tablet, bool sms, bool email)
    {
        using var response = await SendSigning(tablet, "/api/signing/session/preview", Choices(sms, email));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static Task<JsonElement> Preferences(HttpClient leader, Guid patient) =>
        leader.GetFromJsonAsync<JsonElement>($"/api/patients/{patient}/communication-preferences");

    private static async Task Archive(HttpClient leader, Guid patient)
    {
        var record = await leader.GetFromJsonAsync<JsonElement>($"/api/patients/{patient}");
        using var response = await Send(
            leader,
            HttpMethod.Put,
            $"/api/patients/{patient}/active",
            new { active = false, version = record.GetProperty("version").GetInt32() }
        );
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<(Guid Id, string Secret)> CreateRequest(HttpClient client, Guid patient)
    {
        var me = await client.GetFromJsonAsync<JsonElement>("/api/auth/me");
        if (
            me.TryGetProperty("staffMemberId", out var staffProp)
            && staffProp.ValueKind == JsonValueKind.String
            && (!me.TryGetProperty("hasSigningPin", out var hasPinProp) || !hasPinProp.GetBoolean())
        )
        {
            using var setPin = await Send(
                client,
                HttpMethod.Put,
                $"/api/team/members/{staffProp.GetGuid()}/pin",
                new { pin = "135790" }
            );
            Assert.Equal(HttpStatusCode.NoContent, setPin.StatusCode);
        }
        using var created = await Send(
            client,
            HttpMethod.Post,
            "/api/documents/signing-requests",
            new { patientId = patient }
        );
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var body = await created.Content.ReadFromJsonAsync<JsonElement>();
        return (body.GetProperty("requestId").GetGuid(), body.GetProperty("accessSecret").GetString()!);
    }

    [PostgresFact]
    public async Task Setting_a_pin_on_an_inactive_collaborator_is_refused()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var reception = await Employee(world, leader, "Reception");
        var members = await leader.GetFromJsonAsync<PagedResult<TeamMemberView>>("/api/team/members");
        var member = members!.Items.Single(x => x.Id == reception.Id);
        using (
            var deactivate = await Send(
                leader,
                HttpMethod.Put,
                $"/api/team/members/{reception.Id}",
                new UpdateTeamMember(member.Name, false, member.TransferBufferMinutes, member.Version)
            )
        )
            Assert.Equal(HttpStatusCode.OK, deactivate.StatusCode);

        using (
            var pin = await Send(
                leader,
                HttpMethod.Put,
                $"/api/team/members/{reception.Id}/pin",
                new { pin = "2468" }
            )
        )
            Assert.Equal(HttpStatusCode.NotFound, pin.StatusCode);
    }

    [PostgresFact]
    public async Task Concurrent_first_time_pin_sets_do_not_conflict()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var reception = await Employee(world, leader, "Reception");

        var responses = await Task.WhenAll(
            Enumerable
                .Range(0, 6)
                .Select(i =>
                    Send(
                        leader,
                        HttpMethod.Put,
                        $"/api/team/members/{reception.Id}/pin",
                        new { pin = $"1234{i}" }
                    )
                )
        );
        Assert.All(responses, response => Assert.Equal(HttpStatusCode.NoContent, response.StatusCode));
        foreach (var response in responses)
            response.Dispose();
    }

    [PostgresFact]
    public async Task Creating_or_opening_without_a_usable_exit_pin_is_refused_and_abandon_logs_out_both_sessions()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var leaderMember = await LeaderMember(leader);
        var patient = await Patient(leader);

        using (
            var noPin = await Send(
                leader,
                HttpMethod.Post,
                "/api/documents/signing-requests",
                new { patientId = patient }
            )
        )
        {
            Assert.Equal(HttpStatusCode.Conflict, noPin.StatusCode);
            Assert.Contains("SigningPinRequired", await noPin.Content.ReadAsStringAsync());
        }

        // Define PIN, create request, then remove PIN before open: open must refuse without redeeming.
        using (
            var setPin = await Send(
                leader,
                HttpMethod.Put,
                $"/api/team/members/{leaderMember}/pin",
                new { pin = "246810" }
            )
        )
            Assert.Equal(HttpStatusCode.NoContent, setPin.StatusCode);

        var (id, secret) = await CreateRequest(leader, patient);
        using (var removePin = await Send(leader, HttpMethod.Delete, $"/api/team/members/{leaderMember}/pin"))
            Assert.Equal(HttpStatusCode.NoContent, removePin.StatusCode);

        using (var openDenied = await Open(leader, id, secret))
        {
            Assert.Equal(HttpStatusCode.Conflict, openDenied.StatusCode);
            Assert.Contains("SigningPinRequired", await openDenied.Content.ReadAsStringAsync());
        }

        // Re-set PIN, open session, then abandon without PIN: clears both signing and team cookies.
        using (
            var restorePin = await Send(
                leader,
                HttpMethod.Put,
                $"/api/team/members/{leaderMember}/pin",
                new { pin = "246810" }
            )
        )
            Assert.Equal(HttpStatusCode.NoContent, restorePin.StatusCode);
        using (var opened = await Open(leader, id, secret))
            Assert.Equal(HttpStatusCode.NoContent, opened.StatusCode);

        using (var abandoned = await SendSigning(leader, "/api/signing/session/abandon", new { }))
            Assert.Equal(HttpStatusCode.NoContent, abandoned.StatusCode);

        using (var signingAfter = await leader.GetAsync("/api/signing/session"))
            Assert.Equal(HttpStatusCode.Unauthorized, signingAfter.StatusCode);
        using (var teamAfter = await leader.GetAsync("/api/auth/me"))
            Assert.Equal(HttpStatusCode.Unauthorized, teamAfter.StatusCode);
    }

    private static async Task<HttpResponseMessage> Open(HttpClient tablet, Guid id, string secret) =>
        await Send(tablet, HttpMethod.Post, "/api/signing/session/open", new { requestId = id, secret });

    private static async Task<HttpClient> OpenedTablet(World world, Guid id, string secret)
    {
        var tablet = Anonymous(world);
        using var opened = await Open(tablet, id, secret);
        Assert.Equal(HttpStatusCode.NoContent, opened.StatusCode);
        return tablet;
    }

    /// <summary>The tablet uses the CSRF token issued by its own session, as the frontend does (the session's
    /// csrf route when the request is already closed).</summary>
    private static async Task<HttpResponseMessage> SendSigning(HttpClient tablet, string path, object body)
    {
        using var session = await tablet.GetAsync("/api/signing/session");
        var token = session.IsSuccessStatusCode
            ? (await session.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("csrfToken").GetString()
            : await SessionCsrf(tablet);
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.Add("X-CSRF-TOKEN", token);
        return await tablet.SendAsync(request);
    }

    private static async Task<string?> SessionCsrf(HttpClient tablet)
    {
        using var response = await tablet.GetAsync("/api/signing/session/csrf");
        return response.IsSuccessStatusCode
            ? (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()
            : (await tablet.GetFromJsonAsync<JsonElement>("/api/auth/csrf")).GetProperty("token").GetString();
    }

    private static HttpClient Anonymous(World world) =>
        world.Factory.CreateClient(
            new() { BaseAddress = new("https://localhost"), AllowAutoRedirect = false }
        );

    private static async Task<Guid> Patient(HttpClient leader)
    {
        using var created = await Send(
            leader,
            HttpMethod.Post,
            "/api/patients",
            new { name = "Cliente Ficticio " + Guid.NewGuid().ToString("N")[..6] }
        );
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<Guid> LeaderMember(HttpClient leader)
    {
        using var self = await Send(leader, HttpMethod.Post, "/api/team/members/self");
        Assert.Equal(HttpStatusCode.OK, self.StatusCode);
        return (await self.Content.ReadFromJsonAsync<TeamMemberView>())!.Id;
    }

    private async Task<(Guid Id, string Username)> Employee(World world, HttpClient leader, string role)
    {
        var username = "employee-" + Guid.NewGuid().ToString("N");
        using var created = await Send(
            leader,
            HttpMethod.Post,
            "/api/team/members",
            new CreateTeamMember("Colaborador ficticio", username, fixture.Password)
        );
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var member = (await created.Content.ReadFromJsonAsync<TeamMemberView>())!;
        using var assigned = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{member.Id}/assignments/{world.Clinic}",
            new AssignTeamMember(role)
        );
        Assert.True(assigned.StatusCode == HttpStatusCode.OK, await assigned.Content.ReadAsStringAsync());
        return (member.Id, username);
    }

    private sealed class TenantFactory(string connection) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Setup:InitializeOnStart", "false");
            builder.UseSetting("ConnectionStrings:Clinic", connection);
            builder.UseSetting("ConnectionStrings:Admin", connection);
            builder.UseSetting("ConnectionStrings:Entitlements", connection);
            builder.UseSetting(
                "DataProtection:Path",
                Path.Combine(Path.GetTempPath(), "gabineteflow-test-keys")
            );
        }
    }

    private sealed class World(TenantFactory factory, Guid clinic, Guid secondClinic) : IAsyncDisposable
    {
        public TenantFactory Factory { get; } = factory;
        public Guid Clinic { get; } = clinic;
        public Guid SecondClinic { get; } = secondClinic;

        public ValueTask DisposeAsync() => Factory.DisposeAsync();
    }

    private async Task<World> CreateWorld()
    {
        var now = DateTimeOffset.UtcNow;
        var org = new Organization(Guid.NewGuid(), "Signing organization", null, null, now);
        var clinic = Guid.NewGuid();
        var secondClinic = Guid.NewGuid();
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var adminId = await db.Users.Where(x => x.UserName == "admin").Select(x => x.Id).SingleAsync();
        db.Clinics.AddRange(new Clinic(clinic, "Unit A"), new Clinic(secondClinic, "Unit B"));
        db.ClinicOrganizations.AddRange(
            new ClinicOrganization(clinic, org.Id),
            new ClinicOrganization(secondClinic, org.Id)
        );
        db.StaffMembers.Add(new StaffMember(org.Id, adminId, "Líder fictício"));
        await db.SaveChangesAsync();
        await using var admin = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
        );
        await admin.Database.MigrateAsync();
        var sub = new Subscription(
            Guid.NewGuid(),
            org.Id,
            SubscriptionStatus.Active,
            now.AddDays(-1),
            now.AddDays(30),
            10
        );
        admin.AddRange(
            org,
            new Establishment(clinic, org.Id, "Unit A", "Europe/Lisbon", now),
            new Establishment(secondClinic, org.Id, "Unit B", "Europe/Lisbon", now),
            sub,
            new SubscriptionModule(Guid.NewGuid(), sub.Id, "Core", ModuleScope.Organization, null, now),
            new OrganizationLeader(org.Id, adminId)
        );
        await admin.SaveChangesAsync();
        return new(new TenantFactory(fixture.Connection), clinic, secondClinic);
    }

    private static async Task<HttpResponseMessage> Send(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body = null
    )
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        using var request = new HttpRequestMessage(method, path)
        {
            Content = body is null ? null : JsonContent.Create(body),
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        return await client.SendAsync(request);
    }

    private async Task<HttpClient> Login(World world, string username = "admin", Guid? clinic = null)
    {
        var client = world.Factory.CreateClient(
            new() { BaseAddress = new("https://localhost"), AllowAutoRedirect = false }
        );
        client.DefaultRequestHeaders.Add("X-Establishment-Id", (clinic ?? world.Clinic).ToString());
        using var response = await Send(
            client,
            HttpMethod.Post,
            "/api/auth/login",
            new { username, password = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return client;
    }
}
