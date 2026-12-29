using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Services;

internal static class ClinicTimeZoneChangeGuard
{
    internal const string BlockedMessage =
        "Não é possível alterar o fuso horário de um gabinete que já tem horários configurados ou marcações futuras. Contacte o suporte para efetuar esta alteração.";

    internal static bool IsTimeZoneChanging(string currentTimeZone, string targetTimeZone)
    {
        return !string.Equals(currentTimeZone, targetTimeZone, StringComparison.Ordinal);
    }

    internal static bool IsFutureBlockingAppointment(
        AppointmentStatus status,
        DateTimeOffset endsAt,
        DateTimeOffset now
    )
    {
        return endsAt > now && status is AppointmentStatus.Scheduled or AppointmentStatus.Confirmed;
    }

    internal static void EnsureAllowed(
        string currentTimeZone,
        string targetTimeZone,
        bool hasSchedules,
        bool hasFutureAppointments
    )
    {
        if (!IsTimeZoneChanging(currentTimeZone, targetTimeZone))
        {
            return;
        }

        if (hasSchedules || hasFutureAppointments)
        {
            throw new ConflictException(BlockedMessage);
        }
    }

    internal static async Task EnsureCanChangeAsync(
        ApplicationDbContext db,
        Guid clinicId,
        string currentTimeZone,
        string targetTimeZone,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        if (!IsTimeZoneChanging(currentTimeZone, targetTimeZone))
        {
            return;
        }

        var hasSchedules = await db.PractitionerAvailability.AnyAsync(x => x.ClinicId == clinicId, ct);
        if (hasSchedules)
        {
            throw new ConflictException(BlockedMessage);
        }

        var hasFutureAppointments = await db.Appointments.AnyAsync(
            x =>
                x.ClinicId == clinicId
                && x.EndsAt > now
                && (x.Status == AppointmentStatus.Scheduled || x.Status == AppointmentStatus.Confirmed),
            ct
        );
        if (hasFutureAppointments)
        {
            throw new ConflictException(BlockedMessage);
        }
    }
}
