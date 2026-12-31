using GabineteFlow.Domain.Entities;

namespace GabineteFlow.Domain.Security;

public sealed class AppointmentConfirmationOptions(byte[] signingKey, Uri? publicOrigin)
{
    public ReadOnlySpan<byte> SigningKey => signingKey;
    public Uri? PublicOrigin { get; } = publicOrigin;

    public string? TokenFor(Appointment appointment, DateTimeOffset now) =>
        appointment.CanRequestRescheduleByClient(now)
            ? AppointmentConfirmationToken.Create(
                appointment.ClinicId,
                appointment.Id,
                appointment.StartsAt,
                AppointmentConfirmationToken.DefaultExpiry(appointment.StartsAt, appointment.EndsAt),
                SigningKey
            )
            : null;
}
