using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Domain.Security;

namespace GabineteFlow.Domain.Tests;

public sealed class AppointmentConfirmationTokenTests
{
    private static readonly DateTimeOffset Now = new(2031, 7, 1, 9, 0, 0, TimeSpan.FromHours(1));

    private static Appointment Book()
    {
        var clinic = Guid.NewGuid();
        return Appointment.Schedule(
            clinic,
            new Patient(clinic, "Cliente", Now),
            new Service(clinic, "Consulta", 45, 35),
            new Practitioner(clinic, "Profissional"),
            Now.AddDays(1),
            null,
            null,
            null
        );
    }

    [Fact]
    public void Token_binds_clinic_appointment_start_and_utc_expiry_without_padding()
    {
        var appointment = Book();
        var secret = Guid.NewGuid().ToString();
        var key = AppointmentConfirmationToken.DeriveKey(secret);
        Assert.Equal(
            SHA256.HashData(Encoding.UTF8.GetBytes("gabineteflow:appointment-confirmation:v1:" + secret)),
            key
        );
        var expiry = AppointmentConfirmationToken.DefaultExpiry(appointment.StartsAt, appointment.EndsAt);
        Assert.Equal(appointment.EndsAt.AddHours(2), expiry);
        Assert.Equal(TimeSpan.Zero, expiry.Offset);

        var token = AppointmentConfirmationToken.Create(
            appointment.ClinicId,
            appointment.Id,
            appointment.StartsAt,
            expiry,
            key
        );

        Assert.Matches("^[A-Za-z0-9_-]{108}$", token);
        Assert.True(AppointmentConfirmationToken.TryValidate(token, key, out var payload));
        Assert.Equal(appointment.ClinicId, payload.ClinicId);
        Assert.Equal(appointment.Id, payload.AppointmentId);
        Assert.Equal(appointment.StartsAt.ToUnixTimeSeconds(), payload.StartsAtUnixSeconds);
        Assert.Equal(expiry, payload.ExpiresAt);
    }

    [Fact]
    public void Malformed_wrong_key_and_tampered_tokens_fail_closed()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var token = AppointmentConfirmationToken.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Now,
            Now.AddHours(2),
            key
        );
        Assert.False(
            AppointmentConfirmationToken.TryValidate(token, RandomNumberGenerator.GetBytes(32), out _)
        );
        Assert.False(AppointmentConfirmationToken.TryValidate(token, [], out _));
        foreach (var malformed in new[] { "", token[..^1], token + "=", new string('!', token.Length) })
            Assert.False(AppointmentConfirmationToken.TryValidate(malformed, key, out _));

        foreach (var offset in new[] { 0, 1, 17, 33, 41, 49, 80 })
        {
            var bytes = Base64Url.DecodeFromChars(token);
            bytes[offset] ^= 1;
            Assert.False(
                AppointmentConfirmationToken.TryValidate(Base64Url.EncodeToString(bytes), key, out _)
            );
        }
    }

    [Fact]
    public void Expired_tokens_remain_authentic_for_the_explicit_gone_response()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var expiry = Now.AddSeconds(-1);
        var token = AppointmentConfirmationToken.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Now.AddHours(-3),
            expiry,
            key
        );
        Assert.True(AppointmentConfirmationToken.TryValidate(token, key, out var payload));
        Assert.True(payload.ExpiresAt < Now);
    }

    [Fact]
    public void Confirm_clears_the_request_and_replays_do_not_increment_version()
    {
        var appointment = Book();
        appointment.RequestRescheduleByClient("Outro dia", Now);
        Assert.True(appointment.ConfirmByClient(Now));
        Assert.Equal(AppointmentStatus.Confirmed, appointment.Status);
        Assert.Null(appointment.RescheduleRequestedAtUtc);
        Assert.Null(appointment.RescheduleRequestNote);
        Assert.Equal(3, appointment.Version);
        Assert.False(appointment.ConfirmByClient(Now));
        Assert.Equal(3, appointment.Version);
    }

    [Theory]
    [InlineData(AppointmentStatus.Completed)]
    [InlineData(AppointmentStatus.NoShow)]
    [InlineData(AppointmentStatus.Cancelled)]
    public void Final_states_clear_requests_and_reject_client_actions(AppointmentStatus status)
    {
        var appointment = Book();
        appointment.RequestRescheduleByClient("Alterar", Now);
        appointment.Transition(status, appointment.EndsAt);
        Assert.Null(appointment.RescheduleRequestedAtUtc);
        Assert.Null(appointment.RescheduleRequestNote);
        Assert.Throws<ConflictException>(() => appointment.ConfirmByClient(Now));
        Assert.Throws<ConflictException>(() => appointment.RequestRescheduleByClient(null, Now));
        Assert.Equal(3, appointment.Version);
    }

    [Fact]
    public void Pending_and_started_appointments_reject_both_actions()
    {
        var pending = Book();
        pending.MarkOnlineRequest(Now);
        Assert.Throws<ConflictException>(() => pending.ConfirmByClient(Now));
        Assert.Throws<ConflictException>(() => pending.RequestRescheduleByClient(null, Now));
        var started = Book();
        Assert.Throws<ConflictException>(() => started.ConfirmByClient(started.StartsAt));
        Assert.Throws<ConflictException>(() => started.RequestRescheduleByClient(null, started.EndsAt));
        Assert.Equal(1, pending.Version);
        Assert.Equal(1, started.Version);
    }

    [Fact]
    public void Reschedule_request_rejects_an_embedded_nul()
    {
        var appointment = Book();

        var error = Assert.Throws<DomainException>(() =>
            appointment.RequestRescheduleByClient("Outro\0dia", Now)
        );

        Assert.Equal("Nota de remarcação inválida.", error.Message);
        Assert.Null(appointment.RescheduleRequestedAtUtc);
        Assert.Null(appointment.RescheduleRequestNote);
    }

    [Theory]
    [InlineData(AppointmentStatus.Scheduled)]
    [InlineData(AppointmentStatus.Confirmed)]
    public void Requests_preserve_status_and_normalize_before_comparing_notes(AppointmentStatus status)
    {
        var appointment = Book();
        if (status == AppointmentStatus.Confirmed)
            appointment.ConfirmByClient(Now);
        var version = appointment.Version;
        var note = new string('a', 300);
        Assert.True(appointment.RequestRescheduleByClient($"  {note}  ", Now));
        Assert.Equal(note, appointment.RescheduleRequestNote);
        Assert.Equal(Now.ToUniversalTime(), appointment.RescheduleRequestedAtUtc);
        Assert.Equal(TimeSpan.Zero, appointment.RescheduleRequestedAtUtc!.Value.Offset);
        Assert.False(appointment.RequestRescheduleByClient(note, Now.AddMinutes(1)));
        Assert.Throws<DomainException>(() => appointment.RequestRescheduleByClient(note + "b", Now));
        Assert.Equal(Now.ToUniversalTime(), appointment.RescheduleRequestedAtUtc);
        Assert.Equal(version + 1, appointment.Version);
        Assert.True(appointment.RequestRescheduleByClient("  ", Now.AddMinutes(2)));
        Assert.False(appointment.RequestRescheduleByClient(null, Now.AddMinutes(3)));
        Assert.Null(appointment.RescheduleRequestNote);
        Assert.Equal(Now.AddMinutes(2), appointment.RescheduleRequestedAtUtc);
        Assert.Equal(status, appointment.Status);
        Assert.Equal(version + 2, appointment.Version);

        appointment.Reschedule(Now.AddDays(2), 30);
        Assert.Null(appointment.RescheduleRequestedAtUtc);
        Assert.Null(appointment.RescheduleRequestNote);
    }

    [Fact]
    public void Only_approved_future_active_appointments_get_tokens()
    {
        var options = new AppointmentConfirmationOptions(RandomNumberGenerator.GetBytes(32), null);
        var appointment = Book();
        appointment.MarkOnlineRequest(Now);
        Assert.Null(options.TokenFor(appointment, Now));
        appointment.ApproveOnlineRequest();
        Assert.Null(options.TokenFor(appointment, appointment.StartsAt));
        var token = options.TokenFor(appointment, Now);
        Assert.NotNull(token);
        appointment.ConfirmByClient(Now);
        Assert.Equal(token, options.TokenFor(appointment, Now));
        appointment.Transition(AppointmentStatus.Cancelled, Now);
        Assert.Null(options.TokenFor(appointment, Now));
    }
}
