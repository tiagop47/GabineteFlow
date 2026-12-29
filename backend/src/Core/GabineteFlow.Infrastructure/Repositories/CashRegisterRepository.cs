using System.Globalization;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Invoicing;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed class CashRegisterRepository(
    ApplicationDbContext db,
    TimeProvider clock,
    ICallerContextAccessor? caller = null,
    IFiscalPlanner? fiscalPlanner = null
) : ICashRegisterRepository
{
    private readonly ClinicOrganizationScope scope = new(db, caller);

    private Guid? SessionOrganization => scope.SessionOrganization;

    public async Task<CashMovementView> AddCashMovementAsync(
        ClinicContext context,
        CashMovement movement,
        CancellationToken ct
    )
    {
        return (await AddCashMovementWithIdempotencyAsync(context, movement, ct)).Movement;
    }

    public async Task<CreatedCashMovement> AddCashMovementWithIdempotencyAsync(
        ClinicContext context,
        CashMovement movement,
        CancellationToken ct
    )
    {
        var organization = await GetOrganizationIdAsync(context.ClinicId, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var timeZoneId =
            await db
                .Clinics.AsNoTracking()
                .Where(c => c.Id == context.ClinicId)
                .Select(c => c.TimeZone)
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        var tz = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        var today = CashRegisterCalculator.LocalDate(movement.CreatedAt, tz);
        await CashDayLock.AcquireAsync(db, context.ClinicId, today, ct);

        var (appointmentDay, replay) = await PrepareCashMovementAsync(
            context.ClinicId,
            organization,
            movement,
            today,
            tz,
            ct
        );
        if (replay is not null)
        {
            await transaction.CommitAsync(ct);
            return new CreatedCashMovement(replay, true);
        }

        if (fiscalPlanner is not null)
        {
            await fiscalPlanner.PlanCashAsync(organization, movement, today, appointmentDay, timeZoneId, ct);
        }

        db.CashMovements.Add(movement);
        Audit(context.ClinicId, context.ActorId, "CashMovement.Created", movement.Id);
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException ex)
            when (ex.InnerException
                    is PostgresException { ConstraintName: "IX_CashMovements_ClinicId_IdempotencyKey" }
            )
        {
            await transaction.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            var winner =
                await TryReplayCashMovementAsync(context.ClinicId, movement, tz, ct)
                ?? throw new ConflictException("Idempotency-Key já usada com dados diferentes.");
            return new CreatedCashMovement(winner, true);
        }

        if (movement.FiscalChannel == FiscalChannel.Moloni)
        {
            fiscalPlanner?.SignalCommitted();
        }

        return new CreatedCashMovement(
            await ToCashMovementViewAsync(context.ClinicId, movement, tz, ct),
            false
        );
    }

    public async Task<CashMovementView?> GetAppointmentPaymentAsync(
        Guid clinic,
        Guid appointment,
        CancellationToken ct
    )
    {
        var movement = await db
            .CashMovements.AsNoTracking()
            .Where(x =>
                x.ClinicId == clinic && x.AppointmentId == appointment && x.Type == CashMovementType.Income
            )
            .OrderBy(x => x.CreatedAt)
            .ThenBy(x => x.Id)
            .FirstOrDefaultAsync(ct);
        if (movement is null)
        {
            return null;
        }

        var timeZoneId = await db
            .Clinics.AsNoTracking()
            .Where(c => c.Id == clinic)
            .Select(c => c.TimeZone)
            .SingleOrDefaultAsync(ct);
        var tz = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId ?? "Europe/Lisbon");
        var cashDate = movement.CashDate ?? CashRegisterCalculator.LocalDate(movement.CreatedAt, tz);
        var notice = CashRegisterCalculator.NextCashDayNotice(cashDate, movement.CreatedAt, tz, true);
        var patientName = await (
            from booking in db.Appointments.AsNoTracking()
            where booking.ClinicId == clinic && booking.Id == appointment
            join patient in db.Patients.AsNoTracking()
                on new { booking.OrganizationId, Id = booking.PatientId } equals new
                {
                    patient.OrganizationId,
                    patient.Id,
                }
            select patient.Name
        ).SingleAsync(ct);
        return new CashMovementView(
            movement.Id,
            movement.AppointmentId,
            movement.PatientId,
            patientName,
            movement.Type,
            movement.Method,
            movement.Amount,
            movement.Description,
            movement.CreatedAt,
            movement.CreatedBy,
            movement.SaleId,
            cashDate,
            notice,
            movement.FiscalChannel,
            movement.GiftVoucherId
        );
    }

    public async Task<IReadOnlyList<CashMovementView>> ListCashMovementsAsync(
        Guid clinic,
        DateOnly date,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken ct
    )
    {
        var timeZoneId = await db
            .Clinics.AsNoTracking()
            .Where(c => c.Id == clinic)
            .Select(c => c.TimeZone)
            .SingleOrDefaultAsync(ct);
        var tz = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId ?? "Europe/Lisbon");
        var rows = await (
            from m in db.CashMovements.AsNoTracking()
            where
                m.ClinicId == clinic
                && (m.CashDate == date || (m.CashDate == null && m.CreatedAt >= @from && m.CreatedAt < to))
                && (
                    SessionOrganization == null
                    || EF.Property<Guid>(m, "OrganizationId") == SessionOrganization
                )
            orderby m.CreatedAt descending, m.Id descending
            join p in db.Patients.AsNoTracking()
                on new
                {
                    OrganizationId = EF.Property<Guid>(m, "OrganizationId"),
                    Id = m.PatientId,
                } equals new { p.OrganizationId, Id = (Guid?)p.Id }
                into pGroup
            from patient in pGroup.DefaultIfEmpty()
            select new
            {
                m.Id,
                m.AppointmentId,
                m.PatientId,
                PatientName = patient != null ? patient.Name : null,
                m.Type,
                m.Method,
                m.Amount,
                m.Description,
                m.CreatedAt,
                m.CreatedBy,
                m.SaleId,
                m.CashDate,
                m.FiscalChannel,
                m.GiftVoucherId,
            }
        ).ToListAsync(ct);
        return rows.Select(m =>
            {
                var cashDate = m.CashDate ?? date;
                var notice = CashRegisterCalculator.NextCashDayNotice(
                    cashDate,
                    m.CreatedAt,
                    tz,
                    m.AppointmentId.HasValue
                );
                return new CashMovementView(
                    m.Id,
                    m.AppointmentId,
                    m.PatientId,
                    m.PatientName,
                    m.Type,
                    m.Method,
                    m.Amount,
                    m.Description,
                    m.CreatedAt,
                    m.CreatedBy,
                    m.SaleId,
                    cashDate,
                    notice,
                    m.FiscalChannel,
                    m.GiftVoucherId
                );
            })
            .ToList();
    }

    public Task<CashClosure?> GetOpenCashClosureAsync(Guid clinic, DateOnly date, CancellationToken ct)
    {
        return db
            .CashClosures.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ClinicId == clinic && x.Date == date && x.ReopenedAt == null, ct);
    }

    public async Task AddCashClosureAsync(
        CashClosure closure,
        string actor,
        string alreadyClosed,
        CancellationToken ct
    )
    {
        var timeZoneId =
            await db
                .Clinics.AsNoTracking()
                .Where(c => c.Id == closure.ClinicId)
                .Select(c => c.TimeZone)
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        CashRegisterCalculator.RejectFutureClosureDate(
            closure.Date,
            closure.ClosedAt,
            TimeZoneInfo.FindSystemTimeZoneById(timeZoneId)
        );
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await CashDayLock.AcquireAsync(db, closure.ClinicId, closure.Date, ct);
        db.CashClosures.Add(closure);
        Audit(closure.ClinicId, actor, "CashClosure.Created", closure.Id);
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException ex)
            when (ex.InnerException is PostgresException { ConstraintName: "IX_CashClosures_OpenPerDay" })
        {
            throw new ConflictException(alreadyClosed);
        }
    }

    public async Task<(CashClosure Closure, CashRegisterSummary Summary)> CloseCashDayAsync(
        ClinicContext context,
        BlindCashCloseRequest request,
        DateTimeOffset closedAt,
        string alreadyClosed,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var timeZoneId =
            await db
                .Clinics.AsNoTracking()
                .Where(c => c.Id == context.ClinicId)
                .Select(c => c.TimeZone)
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        var tz = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        var closureDate = CashRegisterCalculator.ParseOrToday(request.Date, closedAt, tz);
        CashRegisterCalculator.RejectFutureClosureDate(closureDate, closedAt, tz);
        await CashDayLock.AcquireAsync(db, context.ClinicId, closureDate, ct);
        if (
            await db.CashClosures.AnyAsync(
                x => x.ClinicId == context.ClinicId && x.Date == closureDate && x.ReopenedAt == null,
                ct
            )
        )
        {
            throw new ConflictException(alreadyClosed);
        }

        var (fromUtc, toUtc) = CashRegisterCalculator.DayWindowUtc(closureDate, tz);
        var movements = await ListCashMovementsAsync(context.ClinicId, closureDate, fromUtc, toUtc, ct);
        var summary = CashRegisterCalculator.Summarize(closureDate, movements);
        var closedBy = string.IsNullOrWhiteSpace(context.ActorId) ? "Receção" : context.ActorId;
        var closure = CashRegisterCalculator.BuildClosure(
            context.ClinicId,
            closureDate,
            closedBy,
            closedAt,
            request,
            summary
        );
        db.CashClosures.Add(closure);
        Audit(context.ClinicId, context.ActorId, "CashClosure.Created", closure.Id);
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException ex)
            when (ex.InnerException is PostgresException { ConstraintName: "IX_CashClosures_OpenPerDay" })
        {
            throw new ConflictException(alreadyClosed);
        }

        return (closure, summary);
    }

    public async Task ReopenCashClosureAsync(
        ClinicContext context,
        DateOnly date,
        string reason,
        DateTimeOffset at,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await CashDayLock.AcquireAsync(db, context.ClinicId, date, ct);
        var closure =
            await db.CashClosures.SingleOrDefaultAsync(
                x => x.ClinicId == context.ClinicId && x.Date == date && x.ReopenedAt == null,
                ct
            ) ?? throw new NotFoundException();
        closure.Reopen(context.ActorId, reason, at);
        Audit(context.ClinicId, context.ActorId, "CashClosure.Reopened", closure.Id);
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("Este fecho de caixa já foi reaberto.");
        }
    }

    private IQueryable<Patient> OrganizationPatients(Guid clinic)
    {
        return scope.Patients(clinic);
    }

    private Task<Guid> GetOrganizationIdAsync(Guid clinic, CancellationToken ct)
    {
        return scope.RequireOrganizationIdAsync(clinic, ct);
    }

    private void Audit(Guid clinic, string actor, string action, Guid resource)
    {
        ClinicRepositorySupport.Audit(db, clock, clinic, actor, action, resource);
    }

    private async Task<(DateOnly? AppointmentDay, CashMovementView? Replay)> PrepareCashMovementAsync(
        Guid clinic,
        Guid organization,
        CashMovement movement,
        DateOnly today,
        TimeZoneInfo tz,
        CancellationToken ct
    )
    {
        var replay = await TryReplayCashMovementAsync(clinic, movement, tz, ct);
        if (replay is not null)
        {
            return (null, replay);
        }

        var targetDay = await ResolveCashMovementDateAsync(clinic, today, ct);
        movement.AssignCashDate(targetDay);
        await EnsureCashFloatAvailableAsync(clinic, movement, today, targetDay, tz, ct);
        return await ValidateAndClaimCashAppointmentAsync(clinic, organization, movement, tz, ct);
    }

    private async Task<DateOnly> ResolveCashMovementDateAsync(
        Guid clinic,
        DateOnly today,
        CancellationToken ct
    )
    {
        if (
            await db.CashClosures.AnyAsync(
                x => x.ClinicId == clinic && x.Date == today && x.ReopenedAt == null,
                ct
            )
        )
        {
            // Today's cash was already counted and closed: record in tomorrow's cash in ascending CashDayLock order.
            var targetDay = today.AddDays(1);
            await CashDayLock.AcquireAsync(db, clinic, targetDay, ct);
            if (
                await db.CashClosures.AnyAsync(
                    x => x.ClinicId == clinic && x.Date == targetDay && x.ReopenedAt == null,
                    ct
                )
            )
            {
                throw new ConflictException(
                    $"O fecho de caixa de {targetDay.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)} já foi feito. Peça a um administrador para o reabrir antes de continuar."
                );
            }

            return targetDay;
        }

        return today;
    }

    private async Task EnsureCashFloatAvailableAsync(
        Guid clinic,
        CashMovement movement,
        DateOnly today,
        DateOnly targetDay,
        TimeZoneInfo tz,
        CancellationToken ct
    )
    {
        if (movement.Type != CashMovementType.Float || movement.Method != PaymentMethod.Cash)
        {
            return;
        }

        var (fromUtc, toUtc) = CashRegisterCalculator.DayWindowUtc(targetDay, tz);
        if (
            await db.CashOpenings.AnyAsync(x => x.ClinicId == clinic && x.Date == targetDay, ct)
            || await db.CashMovements.AnyAsync(
                x =>
                    x.ClinicId == clinic
                    && x.Type == CashMovementType.Float
                    && x.Method == PaymentMethod.Cash
                    && (
                        x.CashDate == targetDay
                        || (x.CashDate == null && x.CreatedAt >= fromUtc && x.CreatedAt < toUtc)
                    ),
                ct
            )
        )
        {
            throw new ConflictException(
                targetDay == today
                    ? "A caixa de hoje já tem um fundo de maneio registado. Atualize para ver o valor."
                    : $"A caixa de amanhã ({targetDay.ToString("dd/MM", CultureInfo.InvariantCulture)}) já tem um fundo de maneio registado."
            );
        }
    }

    private async Task<(
        DateOnly? AppointmentDay,
        CashMovementView? Replay
    )> ValidateAndClaimCashAppointmentAsync(
        Guid clinic,
        Guid organization,
        CashMovement movement,
        TimeZoneInfo tz,
        CancellationToken ct
    )
    {
        if (movement.AppointmentId is not Guid appointmentId)
        {
            if (movement.PatientId is { } patientId)
            {
                await EnsurePatientNotAnonymizedAsync(clinic, organization, patientId, ct);
            }

            return (null, null);
        }

        var appointment =
            await db
                .Appointments.AsNoTracking()
                .Where(x => x.ClinicId == clinic && x.Id == appointmentId)
                .Select(x => new { x.PatientId, x.ExpectedPrice })
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        if (movement.PatientId.HasValue && movement.PatientId != appointment.PatientId)
        {
            throw new DomainException("O cliente do movimento não corresponde à marcação.");
        }

        // Lock order: cash-day lock (already held) -> patient lock -> appointment row update.
        await EnsurePatientNotAnonymizedAsync(clinic, organization, appointment.PatientId, ct);
        if (movement.Type != CashMovementType.Income)
        {
            return (null, null);
        }

        var claimed = await TryClaimAppointmentIncomeAsync(
            clinic,
            appointmentId,
            appointment.PatientId,
            appointment.ExpectedPrice,
            movement.Amount,
            ct
        );
        if (!claimed)
        {
            // A retry across cash days may observe the winner only after waiting on the appointment row.
            var replay = await TryReplayCashMovementAsync(clinic, movement, tz, ct);
            if (replay is not null)
            {
                return (null, replay);
            }

            await RejectUnclaimedAppointmentIncomeAsync(
                clinic,
                appointmentId,
                appointment.PatientId,
                movement.Amount,
                ct
            );
        }

        if (fiscalPlanner is null)
        {
            return (null, null);
        }

        var startsAt = await db
            .Appointments.Where(x => x.ClinicId == clinic && x.Id == appointmentId)
            .Select(x => x.StartsAt)
            .SingleAsync(ct);
        return (CashRegisterCalculator.LocalDate(startsAt, tz), null);
    }

    private async Task EnsurePatientNotAnonymizedAsync(
        Guid clinic,
        Guid organization,
        Guid patientId,
        CancellationToken ct
    )
    {
        await AvailabilityRepository.LockPatientAsync(db, clinic, patientId, ct);
        if (
            await db.Patients.AnyAsync(
                x => x.OrganizationId == organization && x.Id == patientId && x.IsAnonymized,
                ct
            )
        )
        {
            throw new ConflictException("Esta ficha foi anonimizada.");
        }
    }

    private Task<bool> TryClaimAppointmentIncomeAsync(
        Guid clinic,
        Guid appointmentId,
        Guid patientId,
        decimal expectedPrice,
        decimal amount,
        CancellationToken ct
    )
    {
        if (amount != expectedPrice)
        {
            throw new DomainException(
                "Registe o valor integral previsto para a marcação. Pagamentos parciais não são suportados."
            );
        }

        // The marker, movement and audit commit together, including when the client closes the receipt.
        return AppointmentPaymentClaim.TryClaimForCashAsync(db, clinic, appointmentId, patientId, amount, ct);
    }

    private async Task RejectUnclaimedAppointmentIncomeAsync(
        Guid clinic,
        Guid appointmentId,
        Guid patientId,
        decimal amount,
        CancellationToken ct
    )
    {
        // Existing payments take precedence, including legacy payments for pending requests.
        var current = await db
            .Appointments.AsNoTracking()
            .Where(x => x.ClinicId == clinic && x.Id == appointmentId)
            .Select(x => new
            {
                x.PendingApproval,
                Changed = x.PatientId != patientId || x.ExpectedPrice != amount,
                Cancelled = x.Status == AppointmentStatus.Cancelled,
                Paid = x.PaymentRecorded
                    || db.CashMovements.Any(m =>
                        m.ClinicId == clinic
                        && m.AppointmentId == appointmentId
                        && m.Type == CashMovementType.Income
                    ),
            })
            .SingleOrDefaultAsync(ct);
        if (current is { Paid: false, Cancelled: true })
        {
            throw new ConflictException("Esta marcação foi cancelada e não pode receber pagamento.");
        }

        if (current is { Paid: false, PendingApproval: true })
        {
            throw new DomainException("Aceite primeiro o pedido online.");
        }

        if (current is { Paid: false, Changed: true })
        {
            throw new ConflictException(
                "A marcação foi alterada entretanto. Atualize antes de registar o pagamento."
            );
        }

        throw new ConflictException(
            "Esta marcação já tem um pagamento registado. Atualize para consultar ou reimprimir o talão."
        );
    }

    private async Task<CashMovementView?> TryReplayCashMovementAsync(
        Guid clinic,
        CashMovement requested,
        TimeZoneInfo tz,
        CancellationToken ct
    )
    {
        if (requested.IdempotencyKey is null)
        {
            return null;
        }

        var existing = await db
            .CashMovements.AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.ClinicId == clinic && x.IdempotencyKey == requested.IdempotencyKey,
                ct
            );
        if (existing is null)
        {
            return null;
        }

        var same =
            existing.Type == requested.Type
            && existing.Method == requested.Method
            && existing.Amount == requested.Amount
            && existing.Description == requested.Description
            && existing.AppointmentId == requested.AppointmentId
            && existing.PatientId == requested.PatientId;
        if (!same)
        {
            throw new ConflictException("Idempotency-Key já usada com dados diferentes.");
        }

        return await ToCashMovementViewAsync(clinic, existing, tz, ct);
    }

    private async Task<CashMovementView> ToCashMovementViewAsync(
        Guid clinic,
        CashMovement movement,
        TimeZoneInfo tz,
        CancellationToken ct
    )
    {
        string? patientName = null;
        if (movement.PatientId.HasValue)
        {
            patientName = await OrganizationPatients(clinic)
                .AsNoTracking()
                .Where(x => x.Id == movement.PatientId.Value)
                .Select(x => x.Name)
                .SingleOrDefaultAsync(ct);
        }

        var cashDate = movement.CashDate ?? CashRegisterCalculator.LocalDate(movement.CreatedAt, tz);
        var notice = CashRegisterCalculator.NextCashDayNotice(
            cashDate,
            movement.CreatedAt,
            tz,
            movement.AppointmentId.HasValue
        );
        return new CashMovementView(
            movement.Id,
            movement.AppointmentId,
            movement.PatientId,
            patientName,
            movement.Type,
            movement.Method,
            movement.Amount,
            movement.Description,
            movement.CreatedAt,
            movement.CreatedBy,
            movement.SaleId,
            cashDate,
            notice,
            movement.FiscalChannel,
            movement.GiftVoucherId
        );
    }
}
