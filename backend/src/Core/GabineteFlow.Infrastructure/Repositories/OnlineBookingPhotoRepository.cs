using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed class OnlineBookingPhotoRepository(ApplicationDbContext db, TimeProvider clock)
    : IOnlineBookingPhotoRepository
{
    public Task<bool> PractitionerExistsAsync(Guid clinic, Guid practitioner, CancellationToken ct)
    {
        return db.Practitioners.AnyAsync(p => p.ClinicId == clinic && p.Id == practitioner, ct);
    }

    public Task<bool> EquipmentExistsAsync(Guid clinic, Guid equipment, CancellationToken ct)
    {
        return db.Equipment.AnyAsync(e => e.ClinicId == clinic && e.Id == equipment, ct);
    }

    public Task<OnlineBookingPhoto?> GetAsync(Guid clinic, Guid practitioner, CancellationToken ct)
    {
        return db.Set<OnlineBookingPhoto>()
            .SingleOrDefaultAsync(p => p.ClinicId == clinic && p.PractitionerId == practitioner, ct);
    }

    public async Task SaveAsync(
        OnlineBookingPhoto photo,
        bool isNew,
        ClinicContext context,
        CancellationToken ct
    )
    {
        if (photo.ClinicId != context.ClinicId)
        {
            throw new NotFoundException();
        }

        if (isNew)
        {
            db.Set<OnlineBookingPhoto>().Add(photo);
        }

        db.AuditEntries.Add(
            new AuditEntry(
                context.ClinicId,
                context.ActorId,
                "OnlineBooking.PhotoUpdated",
                photo.PractitionerId,
                clock.GetUtcNow()
            )
        );
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new StaleVersionException();
        }
        catch (DbUpdateException ex)
            when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new StaleVersionException();
        }
    }

    public Task<OnlineBookingCoverPhoto?> GetCoverAsync(Guid clinic, CancellationToken ct)
    {
        return db.OnlineBookingCoverPhotos.SingleOrDefaultAsync(p => p.ClinicId == clinic, ct);
    }

    public async Task SaveCoverAsync(
        OnlineBookingCoverPhoto photo,
        bool isNew,
        ClinicContext context,
        CancellationToken ct
    )
    {
        if (photo.ClinicId != context.ClinicId)
        {
            throw new NotFoundException();
        }

        if (isNew)
        {
            db.OnlineBookingCoverPhotos.Add(photo);
        }

        db.AuditEntries.Add(
            new AuditEntry(
                context.ClinicId,
                context.ActorId,
                "OnlineBooking.CoverPhotoUpdated",
                photo.ClinicId,
                clock.GetUtcNow()
            )
        );
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new StaleVersionException();
        }
        catch (DbUpdateException ex)
            when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new StaleVersionException();
        }
    }
}
