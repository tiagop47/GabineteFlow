using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Repositories;

internal static class AppointmentPaymentClaim
{
    internal static Task<bool> TryClaimForCashAsync(
        ApplicationDbContext db,
        Guid clinic,
        Guid appointmentId,
        Guid patientId,
        decimal amount,
        CancellationToken ct
    )
    {
        return ExecuteClaimAsync(
            EligibleAppointments(db, clinic, appointmentId)
                .Where(x =>
                    // An approval may move the request to another patient between the read and this claim.
                    x.PatientId == patientId
                    && x.ExpectedPrice == amount
                    && !db.CashMovements.Any(m =>
                        m.ClinicId == clinic
                        && m.AppointmentId == appointmentId
                        && m.Type == CashMovementType.Income
                    )
                ),
            ct
        );
    }

    internal static Task<bool> TryClaimForSessionPackAsync(
        ApplicationDbContext db,
        Guid clinic,
        Guid appointmentId,
        CancellationToken ct
    )
    {
        return ExecuteClaimAsync(
            EligibleAppointments(db, clinic, appointmentId).Where(x => x.ExpectedPrice > 0),
            ct
        );
    }

    private static IQueryable<Appointment> EligibleAppointments(
        ApplicationDbContext db,
        Guid clinic,
        Guid appointmentId
    )
    {
        return db.Appointments.Where(x =>
            x.ClinicId == clinic
            && x.Id == appointmentId
            && !x.PaymentRecorded
            && !x.PendingApproval
            && x.Status != AppointmentStatus.Cancelled
        );
    }

    private static async Task<bool> ExecuteClaimAsync(IQueryable<Appointment> eligible, CancellationToken ct)
    {
        // Atomic compare-and-set on the appointment row: only one settlement wins, and
        // Version+1 invalidates concurrent agenda mutations holding the pre-payment version.
        var claimed = await eligible.ExecuteUpdateAsync(
            set =>
                set.SetProperty(x => x.PaymentRecorded, true).SetProperty(x => x.Version, x => x.Version + 1),
            ct
        );
        return claimed == 1;
    }
}
