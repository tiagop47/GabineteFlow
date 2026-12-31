using GabineteFlow.Domain.Entities;

namespace GabineteFlow.Application.Abstractions;

public sealed record AppointmentConfirmationTarget(
    Appointment Appointment,
    string ClinicName,
    string TimeZone
);

public interface IPublicAppointmentConfirmationRepository
{
    Task<AppointmentConfirmationTarget> GetAsync(Guid clinicId, Guid appointmentId, CancellationToken ct);

    /// <summary>Validates and applies the action under the establishment and appointment locks.
    /// A null audit entry indicates an idempotent no-op.</summary>
    Task<(AppointmentConfirmationTarget Target, bool AlreadyApplied, bool IdempotencyReplayed)> ApplyAsync(
        Guid clinicId,
        Guid appointmentId,
        IdempotencyRecord? request,
        Func<Appointment, IdempotencyRecord?, AuditEntry?> apply,
        CancellationToken ct
    );
}
