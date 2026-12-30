using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Security;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class PublicAppointmentConfirmationTests(PostgresFixture fixture)
    : IClassFixture<PostgresFixture>
{
    private const string Root = "/api/public/appointments/confirm/";
    private const string Confirm = "/confirm";
    private const string Request = "/request-reschedule";

    [PostgresFact]
    public async Task Staff_token_opens_only_the_safe_local_summary_anonymously()
    {
        var appointment = await SeedAsync();
        using var staff = await LoginAsync();
        var details = await StaffViewAsync(staff, appointment.Id);
        var token = details.GetProperty("confirmationToken").GetString();
        Assert.False(string.IsNullOrWhiteSpace(token));

        using var visitor = fixture.Client();
        using var response = await visitor.GetAsync(Root + token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(
            new[]
            {
                "clinicName",
                "serviceName",
                "startsAt",
                "endsAt",
                "timeZone",
                "status",
                "canConfirm",
                "canRequestReschedule",
                "rescheduleRequested",
                "rescheduleRequestedAt",
                "rescheduleRequestNote",
            }.Order(),
            json.EnumerateObject().Select(x => x.Name).Order()
        );

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var clinic = await db.Clinics.AsNoTracking().SingleAsync(c => c.Id == fixture.ClinicId);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(clinic.TimeZone);
        var view = json.Deserialize<PublicAppointmentConfirmationView>(JsonSerializerOptions.Web)!;
        Assert.Equal(clinic.Name, view.ClinicName);
        Assert.Equal(clinic.TimeZone, view.TimeZone);
        Assert.Equal(appointment.ServiceName, view.ServiceName);
        Assert.True(TimeZoneInfo.ConvertTime(appointment.StartsAt, zone).EqualsExact(view.StartsAt));
        Assert.True(TimeZoneInfo.ConvertTime(appointment.EndsAt, zone).EqualsExact(view.EndsAt));
        Assert.Equal("Scheduled", view.Status);
        Assert.True(view.CanConfirm);
        Assert.True(view.CanRequestReschedule);
        Assert.False(view.RescheduleRequested);
        Assert.Null(view.RescheduleRequestedAt);
        Assert.Null(view.RescheduleRequestNote);
    }

    [PostgresFact]
    public async Task Forged_missing_or_wrong_clinic_is_not_found_and_expired_or_moved_is_gone()
    {
        var appointment = await SeedAsync();
        var token = Sign(appointment);
        var tampered = token[..^1] + (token[^1] == 'A' ? "B" : "A");
        using var visitor = fixture.Client();
        foreach (
            var invalid in new[]
            {
                "invalid",
                tampered,
                Sign(appointment, clinicId: Guid.NewGuid()),
                Sign(appointment, appointmentId: Guid.NewGuid()),
            }
        )
        {
            using var response = await visitor.GetAsync(Root + invalid);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        using var forged = await PostAsync(visitor, tampered, Confirm);
        Assert.Equal(HttpStatusCode.NotFound, forged.StatusCode);
        var expired = Sign(appointment, expiresAt: DateTimeOffset.UtcNow.AddMinutes(-1));
        using var stale = await visitor.GetAsync(Root + expired);
        Assert.Equal(HttpStatusCode.Gone, stale.StatusCode);
        using var rejected = await PostAsync(visitor, expired, Request);
        Assert.Equal(HttpStatusCode.Gone, rejected.StatusCode);

        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var current = await db.Appointments.SingleAsync(a =>
                a.ClinicId == fixture.ClinicId && a.Id == appointment.Id
            );
            current.Reschedule(current.StartsAt.AddDays(1), 30);
            await db.SaveChangesAsync();
        }

        using var moved = await visitor.GetAsync(Root + token);
        Assert.Equal(HttpStatusCode.Gone, moved.StatusCode);
        using var oldConfirm = await PostAsync(visitor, token, Confirm);
        Assert.Equal(HttpStatusCode.Gone, oldConfirm.StatusCode);
        await AssertAuditsAsync(appointment.Id);
    }

    [PostgresFact]
    public async Task Suspension_blocks_reads_and_both_writes_even_with_a_signed_token()
    {
        var appointment = await SeedAsync();
        var token = Sign(appointment);
        using var visitor = fixture.Client();
        await using var admin = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
        );
        var id = fixture.ClinicId;
        var now = DateTimeOffset.UtcNow;
        if (!await admin.Organizations.AnyAsync(o => o.Id == id))
            admin.Organizations.Add(new Organization(id, "Instalação", null, null, now));
        var establishment = await admin.Establishments.SingleOrDefaultAsync(e => e.Id == id);
        if (establishment is null)
        {
            establishment = new Establishment(id, id, "Gabinete", "Europe/Lisbon", now);
            admin.Establishments.Add(establishment);
        }

        establishment.Deactivate();
        await admin.SaveChangesAsync();
        try
        {
            using var get = await visitor.GetAsync(Root + token);
            using var confirm = await PostAsync(visitor, token, Confirm);
            using var request = await PostAsync(visitor, token, Request);
            Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, confirm.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, request.StatusCode);
            await AssertAuditsAsync(appointment.Id);
        }
        finally
        {
            establishment.Activate();
            await admin.SaveChangesAsync();
        }
    }

    [PostgresFact]
    public async Task Confirmation_commits_one_audit_and_only_stored_replays_set_the_header_to_true()
    {
        var appointment = await SeedAsync();
        using var visitor = fixture.Client();
        var token = Sign(appointment);
        var key = Guid.NewGuid().ToString();
        using var first = await PostAsync(visitor, token, Confirm, key);
        var confirmed = await ReadActionAsync(first, false);
        Assert.Equal("Confirmed", confirmed.Status);
        Assert.False(confirmed.CanConfirm);
        Assert.True(confirmed.CanRequestReschedule);

        using var replayed = await PostAsync(visitor, token, Confirm, key);
        Assert.Equal(confirmed, await ReadActionAsync(replayed, true, replayed: true));
        using var repeated = await PostAsync(visitor, token, Confirm);
        Assert.Equal(confirmed, await ReadActionAsync(repeated, true));
        var newKey = Guid.NewGuid().ToString();
        using var firstNoOp = await PostAsync(visitor, token, Confirm, newKey);
        Assert.Equal(confirmed, await ReadActionAsync(firstNoOp, true));
        using var replayedNoOp = await PostAsync(visitor, token, Confirm, newKey);
        Assert.Equal(confirmed, await ReadActionAsync(replayedNoOp, true, replayed: true));
        await AssertAuditsAsync(appointment.Id, "Appointment.ConfirmedByClient");
        using var staff = await LoginAsync();
        var details = await StaffViewAsync(staff, appointment.Id);
        Assert.Equal("Confirmed", details.GetProperty("status").GetString());
        Assert.Equal(2, details.GetProperty("version").GetInt32());
        Assert.Equal(token, details.GetProperty("confirmationToken").GetString());
    }

    [PostgresFact]
    public async Task Concurrent_confirmations_with_the_same_key_share_one_commit()
    {
        var appointment = await SeedAsync();
        using var visitor = fixture.Client();
        using var other = fixture.Client();
        var token = Sign(appointment);
        var key = Guid.NewGuid().ToString();
        var responses = await Task.WhenAll(
            PostAsync(visitor, token, Confirm, key),
            PostAsync(other, token, Confirm, key)
        );
        using var first = responses[0];
        using var second = responses[1];
        Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        var results = await Task.WhenAll(
            first.Content.ReadFromJsonAsync<PublicAppointmentConfirmationActionResponse>(),
            second.Content.ReadFromJsonAsync<PublicAppointmentConfirmationActionResponse>()
        );
        Assert.Single(results, result => result!.AlreadyApplied);
        Assert.All(results, result => Assert.Equal("Confirmed", result!.Appointment.Status));
        await AssertAuditsAsync(appointment.Id, "Appointment.ConfirmedByClient");
    }

    [PostgresFact]
    public async Task Reschedule_is_a_request_only_and_an_old_key_cannot_overwrite_a_newer_note()
    {
        var appointment = await SeedAsync();
        var token = Sign(appointment);
        using var visitor = fixture.Client();
        var key = Guid.NewGuid().ToString();
        const string note = "Contactar depois das 15h";
        using var first = await PostAsync(visitor, token, Request, key, new { note = "  " + note + " " });
        var requested = await ReadActionAsync(first, false);
        Assert.Equal("Scheduled", requested.Status);
        Assert.True(requested.RescheduleRequested);
        Assert.NotNull(requested.RescheduleRequestedAt);
        Assert.Null(requested.RescheduleRequestNote);

        using var repeated = await PostAsync(visitor, token, Request, body: new { note });
        var same = await ReadActionAsync(repeated, true);
        Assert.Equal(
            requested.RescheduleRequestedAt!.Value.ToUnixTimeMilliseconds(),
            same.RescheduleRequestedAt!.Value.ToUnixTimeMilliseconds()
        );
        using var conflict = await PostAsync(visitor, token, Request, key, new { note = "Outra" });
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        using var staff = await LoginAsync();
        var details = await StaffViewAsync(staff, appointment.Id);
        Assert.Equal("Scheduled", details.GetProperty("status").GetString());
        Assert.Equal(2, details.GetProperty("version").GetInt32());
        Assert.Equal(note, details.GetProperty("rescheduleRequestNote").GetString());
        Assert.Equal(
            same.RescheduleRequestedAt,
            details.GetProperty("rescheduleRequestedAt").GetDateTimeOffset()
        );
        await AssertAuditsAsync(appointment.Id, "Appointment.RescheduleRequestedByClient");

        using var update = await PostAsync(visitor, token, Request, body: new { note = "Mais tarde" });
        await ReadActionAsync(update, false);
        using var replay = await PostAsync(visitor, token, Request, key, new { note });
        await ReadActionAsync(replay, true, replayed: true);
        var current = await StaffViewAsync(staff, appointment.Id);
        Assert.Equal("Mais tarde", current.GetProperty("rescheduleRequestNote").GetString());
        Assert.Equal(3, current.GetProperty("version").GetInt32());
        var summary = await visitor.GetFromJsonAsync<PublicAppointmentConfirmationView>(Root + token);
        Assert.True(summary!.RescheduleRequested);
        Assert.Null(summary.RescheduleRequestNote);
        await AssertAuditsAsync(
            appointment.Id,
            "Appointment.RescheduleRequestedByClient",
            "Appointment.RescheduleRequestedByClient"
        );
    }

    [PostgresFact]
    public async Task Reschedule_accepts_an_empty_body_and_enforces_note_length()
    {
        var appointment = await SeedAsync(AppointmentStatus.Confirmed);
        var token = Sign(appointment);
        using var visitor = fixture.Client();
        using var tooLong = await PostAsync(
            visitor,
            token,
            Request,
            body: new { note = new string('x', 301) }
        );
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        using var empty = await PostAsync(visitor, token, Request);
        var requested = await ReadActionAsync(empty, false);
        Assert.True(requested.RescheduleRequested);
        Assert.Equal("Confirmed", requested.Status);
        using var repeated = await PostAsync(visitor, token, Request, body: new { note = " " });
        await ReadActionAsync(repeated, true);
        await AssertAuditsAsync(appointment.Id, "Appointment.RescheduleRequestedByClient");
    }

    [PostgresFact]
    public async Task Final_or_started_appointments_reject_both_actions_and_do_not_issue_new_tokens()
    {
        using var visitor = fixture.Client();
        using var staff = await LoginAsync();
        foreach (var status in Enum.GetValues<AppointmentStatus>())
        {
            var appointment = await SeedAsync(
                status,
                started: status is AppointmentStatus.Scheduled or AppointmentStatus.Confirmed
            );
            var token = Sign(appointment);
            using var confirm = await PostAsync(visitor, token, Confirm);
            using var request = await PostAsync(visitor, token, Request);
            Assert.Equal(HttpStatusCode.Conflict, confirm.StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, request.StatusCode);
            await AssertAuditsAsync(appointment.Id);
            var details = await StaffViewAsync(staff, appointment.Id);
            Assert.Equal(JsonValueKind.Null, details.GetProperty("confirmationToken").ValueKind);
        }
    }

    [PostgresFact]
    public async Task Anonymous_reads_are_rate_limited_per_address_across_different_tokens()
    {
        using var visitor = fixture.Client();
        for (var i = 0; i < 30; i++)
        {
            using var invalid = await visitor.GetAsync(Root + i);
            Assert.Equal(HttpStatusCode.NotFound, invalid.StatusCode);
        }
        using var denied = await visitor.GetAsync(Root + "another");
        Assert.Equal(HttpStatusCode.TooManyRequests, denied.StatusCode);
    }

    private async Task<Appointment> SeedAsync(
        AppointmentStatus status = AppointmentStatus.Scheduled,
        bool started = false
    )
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var clinic = fixture.ClinicId;
        var organization = await db
            .ClinicOrganizations.Where(c => c.ClinicId == clinic)
            .Select(c => c.OrganizationId)
            .SingleAsync();
        var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var patient = new Patient(
            organization,
            "Cliente privado",
            now,
            "cliente@example.test",
            "912345678",
            Guid.NewGuid().ToString("N")[..16]
        );
        var service = new Service(clinic, "Consulta", 30, 25);
        var practitioner = new Practitioner(clinic, "Profissional");
        var appointment = Appointment.Schedule(
            clinic,
            patient,
            service,
            practitioner,
            started ? now.AddMinutes(-10) : now.AddDays(7),
            null,
            null,
            "Observação privada"
        );
        if (status != AppointmentStatus.Scheduled)
            appointment.Transition(status, appointment.EndsAt);
        db.AddRange(patient, service, practitioner, appointment);
        await db.SaveChangesAsync();
        return appointment;
    }

    private string Sign(
        Appointment appointment,
        Guid? clinicId = null,
        Guid? appointmentId = null,
        DateTimeOffset? expiresAt = null
    ) =>
        AppointmentConfirmationToken.Create(
            clinicId ?? appointment.ClinicId,
            appointmentId ?? appointment.Id,
            appointment.StartsAt,
            expiresAt ?? AppointmentConfirmationToken.DefaultExpiry(appointment.StartsAt, appointment.EndsAt),
            fixture.Factory.Services.GetRequiredService<AppointmentConfirmationOptions>().SigningKey
        );

    private static Task<HttpResponseMessage> PostAsync(
        HttpClient client,
        string token,
        string action,
        string? key = null,
        object? body = null
    ) => OnlineBookingTests.Send(client, HttpMethod.Post, Root + token + action, body, key);

    private static async Task<PublicAppointmentConfirmationView> ReadActionAsync(
        HttpResponseMessage response,
        bool alreadyApplied,
        bool replayed = false
    )
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            replayed ? "true" : "false",
            Assert.Single(response.Headers.GetValues("Idempotency-Replayed"))
        );
        var result = await response.Content.ReadFromJsonAsync<PublicAppointmentConfirmationActionResponse>();
        Assert.Equal(alreadyApplied, result!.AlreadyApplied);
        return result.Appointment;
    }

    private async Task AssertAuditsAsync(Guid appointmentId, params string[] expected)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var actions = await db
            .AuditEntries.AsNoTracking()
            .Where(a =>
                a.ClinicId == fixture.ClinicId
                && a.ResourceId == appointmentId
                && a.ActorId == "public-client"
            )
            .Select(a => a.Action)
            .ToListAsync();
        Assert.Equal(expected.Order(), actions.Order());
    }

    private async Task<HttpClient> LoginAsync()
    {
        var staff = fixture.Client();
        using var login = await OnlineBookingTests.Send(
            staff,
            HttpMethod.Post,
            "/api/auth/login",
            new { username = "admin", password = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        return staff;
    }

    private static async Task<JsonElement> StaffViewAsync(HttpClient staff, Guid id)
    {
        var details = await staff.GetFromJsonAsync<JsonElement>($"/api/appointments/{id}");
        return details.GetProperty("appointment");
    }
}
