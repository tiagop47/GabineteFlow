using GabineteFlow.Application.Abstractions;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure.Integrations;
using GabineteFlow.Persistence.Postgres;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed class PublicAppointmentConfirmationRepository(ApplicationDbContext db)
    : IPublicAppointmentConfirmationRepository
{
    public async Task<AppointmentConfirmationTarget> GetAsync(
        Guid clinicId,
        Guid appointmentId,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var target = await LoadAsync(clinicId, appointmentId, forUpdate: false, ct);
        await transaction.CommitAsync(ct);
        return target;
    }

    public async Task<(
        AppointmentConfirmationTarget Target,
        bool AlreadyApplied,
        bool IdempotencyReplayed
    )> ApplyAsync(
        Guid clinicId,
        Guid appointmentId,
        IdempotencyRecord? request,
        Func<Appointment, IdempotencyRecord?, AuditEntry?> apply,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var target = await LoadAsync(clinicId, appointmentId, forUpdate: true, ct);
        var previous = request is null
            ? null
            : await db
                .IdempotencyRecords.AsNoTracking()
                .SingleOrDefaultAsync(
                    x =>
                        x.ClinicId == clinicId
                        && x.AppointmentId == appointmentId
                        && x.ActorId == request.ActorId
                        && x.Key == request.Key,
                    ct
                );

        var audit = apply(target.Appointment, previous);
        if (audit is not null)
            db.AuditEntries.Add(audit);
        var newRequest = previous is null ? request : null;
        if (newRequest is not null)
            db.IdempotencyRecords.Add(newRequest);
        if (audit is not null || newRequest is not null)
            await db.SaveChangesAsync(ct);

        await transaction.CommitAsync(ct);
        return (target, audit is null, previous is not null);
    }

    private async Task<AppointmentConfirmationTarget> LoadAsync(
        Guid clinicId,
        Guid appointmentId,
        bool forUpdate,
        CancellationToken ct
    )
    {
        await AdminEstablishmentStatusReader.RequireActiveAsync(db, clinicId, ct);
        var query = db.Appointments.Where(a => a.ClinicId == clinicId && a.Id == appointmentId);
        // Serialize public retries before looking up the key or inspecting the current status.
        var appointment =
            await (forUpdate ? query.ForUpdate() : query.AsNoTracking()).SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        var clinic =
            await db
                .Clinics.AsNoTracking()
                .Where(c => c.Id == clinicId)
                .Select(c => new { c.Name, c.TimeZone })
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        return new(appointment, clinic.Name, clinic.TimeZone);
    }
}
