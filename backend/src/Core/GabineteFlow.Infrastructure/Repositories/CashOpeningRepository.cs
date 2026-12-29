using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed class CashOpeningRepository(ApplicationDbContext db) : ICashOpeningRepository
{
    private const string AlreadyOpen = "A caixa de hoje já foi aberta. Atualize para ver o valor registado.";

    public async Task<CashOpeningStatus> GetStatusAsync(
        Guid clinic,
        DateOnly today,
        TimeZoneInfo zone,
        CancellationToken ct
    )
    {
        var opening = await db
            .CashOpenings.AsNoTracking()
            .Where(x => x.ClinicId == clinic && x.Date == today)
            .Select(x => new { x.Amount, x.SuggestedAmount })
            .SingleOrDefaultAsync(ct);
        var lastClose = await LastCloseAsync(clinic, today, ct);
        var suggested = opening is null ? lastClose?.CountedCash : opening.SuggestedAmount;
        var manualFloat = opening is null && await HasFloatTodayAsync(clinic, today, zone, ct);
        return new CashOpeningStatus(
            today,
            opening is not null || manualFloat,
            opening?.Amount,
            suggested,
            opening is not null && suggested is not null ? opening.Amount - suggested : null,
            lastClose?.Date,
            lastClose is not null && await CashMovedSinceAsync(clinic, lastClose.Date, today, zone, ct)
        );
    }

    public async Task OpenAsync(
        ClinicContext context,
        decimal amount,
        DateOnly today,
        TimeZoneInfo zone,
        DateTimeOffset at,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await CashDayLock.AcquireAsync(db, context.ClinicId, today, ct);
        if (
            await db.CashClosures.AnyAsync(
                x => x.ClinicId == context.ClinicId && x.Date == today && x.ReopenedAt == null,
                ct
            )
        )
        {
            throw new ConflictException("O fecho de caixa de hoje já foi feito.");
        }

        if (
            await db.CashOpenings.AnyAsync(x => x.ClinicId == context.ClinicId && x.Date == today, ct)
            || await HasFloatTodayAsync(context.ClinicId, today, zone, ct)
        )
        {
            throw new ConflictException(AlreadyOpen);
        }

        var lastClose = await LastCloseAsync(context.ClinicId, today, ct);
        var opening = new CashOpening(
            context.ClinicId,
            today,
            amount,
            lastClose?.CountedCash,
            context.ActorId,
            at
        );
        db.CashOpenings.Add(opening);
        // A drawer may start empty: the opening is still recorded, but a movement must be above zero.
        if (amount > 0)
        {
            db.CashMovements.Add(
                CashMovement.Create(
                    context.ClinicId,
                    CashMovementType.Float,
                    PaymentMethod.Cash,
                    amount,
                    "Abertura de caixa",
                    context.ActorId,
                    at,
                    cashDate: today
                )
            );
        }

        db.AuditEntries.Add(
            new AuditEntry(context.ClinicId, context.ActorId, "CashOpening.Created", opening.Id, at)
        );
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505" })
        {
            throw new ConflictException(AlreadyOpen);
        }
    }

    private Task<LastClose?> LastCloseAsync(Guid clinic, DateOnly today, CancellationToken ct)
    {
        return db
            .CashClosures.AsNoTracking()
            .Where(x => x.ClinicId == clinic && x.Date < today && x.ReopenedAt == null)
            .OrderByDescending(x => x.Date)
            .Select(x => new LastClose(x.Date, x.CountedCash))
            .FirstOrDefaultAsync(ct);
    }

    private Task<bool> HasFloatTodayAsync(
        Guid clinic,
        DateOnly today,
        TimeZoneInfo zone,
        CancellationToken ct
    )
    {
        var (from, to) = (StartOf(today, zone), StartOf(today.AddDays(1), zone));
        return db.CashMovements.AnyAsync(
            x =>
                x.ClinicId == clinic
                && x.Type == CashMovementType.Float
                && x.Method == PaymentMethod.Cash
                && (x.CashDate == today || (x.CashDate == null && x.CreatedAt >= from && x.CreatedAt < to)),
            ct
        );
    }

    private Task<bool> CashMovedSinceAsync(
        Guid clinic,
        DateOnly closed,
        DateOnly today,
        TimeZoneInfo zone,
        CancellationToken ct
    )
    {
        var (from, to) = (StartOf(closed.AddDays(1), zone), StartOf(today, zone));
        return db.CashMovements.AnyAsync(
            x =>
                x.ClinicId == clinic
                && x.Method == PaymentMethod.Cash
                && (
                    (x.CashDate != null && x.CashDate > closed && x.CashDate < today)
                    || (x.CashDate == null && x.CreatedAt >= from && x.CreatedAt < to)
                ),
            ct
        );
    }

    private static DateTimeOffset StartOf(DateOnly day, TimeZoneInfo zone)
    {
        return Rules.LocalDayStartUtc(day, zone);
    }

    private sealed record LastClose(DateOnly Date, decimal CountedCash);
}
