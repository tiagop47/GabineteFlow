using System.Security.Cryptography;
using System.Text;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Domain.Security;

namespace GabineteFlow.Application.Services;

public sealed class PublicAppointmentConfirmationService(
    IPublicAppointmentConfirmationRepository repository,
    AppointmentConfirmationOptions options,
    TimeProvider clock
) : IPublicAppointmentConfirmationService
{
    private const string Actor = "public-client";

    public async Task<PublicAppointmentConfirmationView> GetAsync(string token, CancellationToken ct)
    {
        var payload = Authenticate(token);
        var target = await repository.GetAsync(payload.ClinicId, payload.AppointmentId, ct);
        var now = clock.GetUtcNow();
        EnsureCurrent(payload, target.Appointment, now);
        return View(target, now);
    }

    public Task<PublicAppointmentConfirmationActionResult> ConfirmAsync(
        string token,
        string? idempotencyKey,
        CancellationToken ct
    ) =>
        ApplyAsync(
            token,
            idempotencyKey,
            "Appointment.ConfirmedByClient",
            null,
            (appointment, now) => appointment.ConfirmByClient(now),
            ct
        );

    public Task<PublicAppointmentConfirmationActionResult> RequestRescheduleAsync(
        string token,
        string? note,
        string? idempotencyKey,
        CancellationToken ct
    ) =>
        ApplyAsync(
            token,
            idempotencyKey,
            "Appointment.RescheduleRequestedByClient",
            note,
            (appointment, now) => appointment.RequestRescheduleByClient(note, now),
            ct
        );

    private async Task<PublicAppointmentConfirmationActionResult> ApplyAsync(
        string token,
        string? idempotencyKey,
        string action,
        string? note,
        Func<Appointment, DateTimeOffset, bool> change,
        CancellationToken ct
    )
    {
        var payload = Authenticate(token);
        var request = string.IsNullOrWhiteSpace(idempotencyKey)
            ? null
            : new IdempotencyRecord(
                payload.ClinicId,
                $"{Actor}:{payload.AppointmentId:N}:{action}",
                Hash(Rules.Text(idempotencyKey, 100, "Idempotency-Key")),
                Hash($"{payload.StartsAtUnixSeconds}:{note?.Trim()}"),
                payload.AppointmentId
            );

        var (target, alreadyApplied, idempotencyReplayed) = await repository.ApplyAsync(
            payload.ClinicId,
            payload.AppointmentId,
            request,
            (appointment, previous) =>
            {
                var now = clock.GetUtcNow();
                EnsureCurrent(payload, appointment, now);
                if (appointment.StartsAt <= now)
                    throw new ConflictException("Esta marcação já passou.");
                if (previous is not null)
                {
                    if (previous.RequestHash != request!.RequestHash)
                        throw new ConflictException("Idempotency-Key já usada com dados diferentes.");

                    // Replaying an older request must never overwrite a later edit to the note.
                    if (appointment.CanRequestRescheduleByClient(now))
                        return null;
                }

                return change(appointment, now)
                    ? new AuditEntry(appointment.ClinicId, Actor, action, appointment.Id, now)
                    : null;
            },
            ct
        );

        return new(new(View(target, clock.GetUtcNow()), alreadyApplied), idempotencyReplayed);
    }

    private static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private AppointmentConfirmationTokenPayload Authenticate(string token) =>
        AppointmentConfirmationToken.TryValidate(token, options.SigningKey, out var payload)
            ? payload
            : throw new NotFoundException("Ligação de confirmação inválida.");

    private static void EnsureCurrent(
        AppointmentConfirmationTokenPayload payload,
        Appointment appointment,
        DateTimeOffset now
    )
    {
        if (appointment.ClinicId != payload.ClinicId || appointment.Id != payload.AppointmentId)
            throw new NotFoundException();
        if (
            now > payload.ExpiresAt
            || appointment.StartsAt.ToUnixTimeSeconds() != payload.StartsAtUnixSeconds
        )
            throw new GoneException("A ligação de confirmação expirou ou o horário foi alterado.");
    }

    private static PublicAppointmentConfirmationView View(
        AppointmentConfirmationTarget target,
        DateTimeOffset now
    )
    {
        var appointment = target.Appointment;
        var zone = TimeZoneInfo.FindSystemTimeZoneById(target.TimeZone);
        var active = appointment.CanRequestRescheduleByClient(now);
        return new(
            target.ClinicName,
            appointment.ServiceName,
            TimeZoneInfo.ConvertTime(appointment.StartsAt, zone),
            TimeZoneInfo.ConvertTime(appointment.EndsAt, zone),
            target.TimeZone,
            appointment.Status.ToString(),
            active && appointment.Status == AppointmentStatus.Scheduled,
            active,
            appointment.RescheduleRequestedAtUtc.HasValue,
            appointment.RescheduleRequestedAtUtc,
            // Free text may contain contact details. Only the authenticated agenda can read it.
            RescheduleRequestNote: null
        );
    }
}
