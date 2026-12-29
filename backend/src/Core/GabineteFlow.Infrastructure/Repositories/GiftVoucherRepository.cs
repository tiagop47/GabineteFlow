using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Persistence.Postgres;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed class GiftVoucherRepository(
    ApplicationDbContext db,
    TimeProvider clock,
    ICallerContextAccessor? caller = null
) : IGiftVoucherRepository
{
    private const int MaxListedVouchers = 500;
    private const int MaxCodeAttempts = 3;
    private readonly ClinicOrganizationScope scope = new(db, caller);

    private Guid? SessionOrganization => scope.SessionOrganization;

    private static readonly HashSet<string> Statuses = new(StringComparer.Ordinal)
    {
        "Active",
        "Expired",
        "Redeemed",
        "Voided",
    };

    public async Task<IReadOnlyList<GiftVoucherView>> ListAsync(
        Guid clinicId,
        string? query,
        string? status,
        CancellationToken ct
    )
    {
        var now = clock.GetUtcNow();
        string? statusFilter = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            statusFilter = Statuses.FirstOrDefault(x =>
                string.Equals(x, status.Trim(), StringComparison.OrdinalIgnoreCase)
            );
            if (statusFilter is null)
            {
                throw new DomainException("Estado de vale inválido.");
            }
        }

        var term = query?.Trim();
        IQueryable<GiftVoucher> vouchers = db
            .GiftVouchers.AsNoTracking()
            .Where(x =>
                x.ClinicId == clinicId
                && (
                    SessionOrganization == null
                    || EF.Property<Guid>(x, "OrganizationId") == SessionOrganization
                )
            );
        if (statusFilter is not null)
        {
            vouchers = statusFilter switch
            {
                "Voided" => vouchers.Where(x => x.VoidedAtUtc != null),
                "Redeemed" => vouchers.Where(x => x.VoidedAtUtc == null && x.RemainingAmount == 0),
                "Expired" => vouchers.Where(x =>
                    x.VoidedAtUtc == null
                    && x.RemainingAmount > 0
                    && x.ExpiresAtUtc != null
                    && x.ExpiresAtUtc <= now
                ),
                _ => vouchers.Where(x =>
                    x.VoidedAtUtc == null
                    && x.RemainingAmount > 0
                    && (x.ExpiresAtUtc == null || x.ExpiresAtUtc > now)
                ),
            };
        }

        if (!string.IsNullOrEmpty(term))
        {
            var escaped = term.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
            var pattern = $"%{escaped}%";
            vouchers = vouchers.Where(x =>
                EF.Functions.ILike(
                    ApplicationDbContext.Unaccent(x.Code),
                    ApplicationDbContext.Unaccent(pattern),
                    "\\"
                )
                || (
                    x.RecipientName != null
                    && EF.Functions.ILike(
                        ApplicationDbContext.Unaccent(x.RecipientName),
                        ApplicationDbContext.Unaccent(pattern),
                        "\\"
                    )
                )
                || (
                    x.BuyerName != null
                    && EF.Functions.ILike(
                        ApplicationDbContext.Unaccent(x.BuyerName),
                        ApplicationDbContext.Unaccent(pattern),
                        "\\"
                    )
                )
                || (
                    x.Notes != null
                    && EF.Functions.ILike(
                        ApplicationDbContext.Unaccent(x.Notes),
                        ApplicationDbContext.Unaccent(pattern),
                        "\\"
                    )
                )
            );
        }

        var rows = await vouchers
            .OrderByDescending(x => x.IssuedAtUtc)
            .ThenByDescending(x => x.Id)
            .Take(MaxListedVouchers)
            .ToListAsync(ct);
        var ids = rows.Select(x => x.Id).ToList();
        var entries = await EntriesAsync(clinicId, ids, ct);
        return rows.Select(x => View(x, entries.GetValueOrDefault(x.Id) ?? [], now)).ToList();
    }

    public async Task<GiftVoucherView> GetByCodeAsync(Guid clinicId, string code, CancellationToken ct)
    {
        var normalized = Rules.Text(code, GiftVoucher.MaxCodeLength, "Código").ToUpperInvariant();
        var voucher =
            await db
                .GiftVouchers.AsNoTracking()
                .SingleOrDefaultAsync(
                    x =>
                        x.ClinicId == clinicId
                        && x.Code == normalized
                        && (
                            SessionOrganization == null
                            || EF.Property<Guid>(x, "OrganizationId") == SessionOrganization
                        ),
                    ct
                )
            ?? throw new NotFoundException();
        return await ViewAsync(clinicId, voucher.Id, ct);
    }

    public async Task<IssuedGiftVoucher> IssueAsync(
        ClinicContext context,
        IssueGiftVoucherRequest request,
        string? idempotencyKey,
        CancellationToken ct
    )
    {
        var key = Rules.Text(idempotencyKey, GiftVoucher.MaxIdempotencyKeyLength, "Idempotency-Key");
        var now = clock.GetUtcNow();
        var day = await ClinicDayAsync(context.ClinicId, now, ct);
        for (var attempt = 1; ; attempt++)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await CashDayLock.AcquireAsync(db, context.ClinicId, day, ct);
            await db.Database.AdvisoryLockAsync($"{context.ClinicId:N}:voucher:issue:{key}", ct);
            var existing = await db
                .GiftVouchers.AsNoTracking()
                .SingleOrDefaultAsync(
                    x =>
                        x.ClinicId == context.ClinicId
                        && x.IdempotencyKey == key
                        && (
                            SessionOrganization == null
                            || EF.Property<Guid>(x, "OrganizationId") == SessionOrganization
                        ),
                    ct
                );
            if (existing is not null)
            {
                EnsureSameIssue(existing, request);
                await transaction.CommitAsync(ct);
                return new IssuedGiftVoucher(await ViewAsync(context.ClinicId, existing.Id, ct), true);
            }

            await EnsureDayOpenAsync(context.ClinicId, day, ct);
            var organization = await scope.RequireOrganizationIdAsync(context.ClinicId, ct);
            if (request.PatientId.HasValue)
            {
                await AvailabilityRepository.LockPatientAsync(
                    db,
                    context.ClinicId,
                    request.PatientId.Value,
                    ct
                );
            }

            await EnsurePatientAsync(organization, request.PatientId, ct);
            var expiresAt = request.ValidityDays is { } days ? now.AddDays(days) : (DateTimeOffset?)null;
            var voucher = new GiftVoucher(
                context.ClinicId,
                request.Amount,
                request.PaymentMethod,
                context.ActorId,
                now,
                key,
                request.RecipientName,
                request.BuyerName,
                request.Notes,
                request.PatientId,
                expiresAt
            );
            db.GiftVouchers.Add(voucher);
            db.GiftVoucherLedgerEntries.Add(
                GiftVoucherLedgerEntry.Issue(
                    context.ClinicId,
                    voucher.Id,
                    voucher.InitialAmount,
                    key,
                    context.ActorId,
                    now
                )
            );
            // The money enters the register once, here; redemptions never move cash again.
            var movement = CashMovement.Create(
                context.ClinicId,
                CashMovementType.Income,
                voucher.PaymentMethod,
                voucher.InitialAmount,
                $"Emissão de vale {voucher.Code}",
                context.ActorId,
                now,
                patientId: voucher.PatientId,
                giftVoucherId: voucher.Id,
                idempotencyKey: key,
                cashDate: day
            );
            db.CashMovements.Add(movement);
            Audit(context, "GiftVoucher.Issued", voucher.Id);
            try
            {
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return new IssuedGiftVoucher(await ViewAsync(context.ClinicId, voucher.Id, ct), false);
            }
            catch (DbUpdateException ex) when (IsUniqueViolation(ex))
            {
                await transaction.RollbackAsync(ct);
                db.ChangeTracker.Clear();
                if (IsCodeViolation(ex) && attempt < MaxCodeAttempts)
                {
                    continue;
                }

                var replay = await TryIssueReplayAsync(context.ClinicId, key, request, ct);
                if (replay is not null)
                {
                    return replay;
                }

                throw new ConflictException("Idempotency-Key já usada noutra operação.");
            }
        }
    }

    public async Task<RedeemedGiftVoucher> RedeemAsync(
        ClinicContext context,
        Guid id,
        RedeemGiftVoucherRequest request,
        string? idempotencyKey,
        CancellationToken ct
    )
    {
        var key = Rules.Text(idempotencyKey, GiftVoucher.MaxIdempotencyKeyLength, "Idempotency-Key");
        var normalizedRef = Rules.PlainText(
            request.Reference,
            GiftVoucherLedgerEntry.MaxReferenceLength,
            "Referência"
        );
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // One redemption at a time per voucher: the advisory lock serializes retries and concurrent tills.
        await db.Database.AdvisoryLockAsync($"{context.ClinicId:N}:voucher:{id:N}", ct);
        var replay = await RedeemReplayAsync(context.ClinicId, key, id, request.Amount, normalizedRef, ct);
        if (replay is not null)
        {
            await transaction.CommitAsync(ct);
            return replay;
        }

        var voucher =
            await db.GiftVouchers.SingleOrDefaultAsync(
                x =>
                    x.ClinicId == context.ClinicId
                    && x.Id == id
                    && (
                        SessionOrganization == null
                        || EF.Property<Guid>(x, "OrganizationId") == SessionOrganization
                    ),
                ct
            )
            ?? throw new NotFoundException();
        if (voucher.Version != request.Version)
        {
            throw new StaleVersionException();
        }

        var now = clock.GetUtcNow();
        voucher.Redeem(request.Amount, now);
        db.GiftVoucherLedgerEntries.Add(
            GiftVoucherLedgerEntry.Redeem(
                context.ClinicId,
                voucher.Id,
                request.Amount,
                voucher.RemainingAmount,
                key,
                context.ActorId,
                now,
                normalizedRef
            )
        );
        Audit(context, "GiftVoucher.Redeemed", voucher.Id);
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new StaleVersionException();
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            await transaction.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            // The same key may have won on another voucher while this one waited on its own lock.
            return await RedeemReplayAsync(context.ClinicId, key, id, request.Amount, normalizedRef, ct)
                ?? throw new ConflictException("Idempotency-Key já usada noutra operação.");
        }

        return new RedeemedGiftVoucher(await ViewAsync(context.ClinicId, voucher.Id, ct), false);
    }

    public async Task<GiftVoucherView> VoidAsync(
        ClinicContext context,
        Guid id,
        VoidGiftVoucherRequest request,
        CancellationToken ct
    )
    {
        var now = clock.GetUtcNow();
        var day = await ClinicDayAsync(context.ClinicId, now, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await CashDayLock.AcquireAsync(db, context.ClinicId, day, ct);
        await db.Database.AdvisoryLockAsync($"{context.ClinicId:N}:voucher:{id:N}", ct);
        await EnsureDayOpenAsync(context.ClinicId, day, ct);
        var voucher =
            await db.GiftVouchers.SingleOrDefaultAsync(
                x =>
                    x.ClinicId == context.ClinicId
                    && x.Id == id
                    && (
                        SessionOrganization == null
                        || EF.Property<Guid>(x, "OrganizationId") == SessionOrganization
                    ),
                ct
            )
            ?? throw new NotFoundException();
        if (voucher.Version != request.Version)
        {
            throw new StaleVersionException();
        }

        var remaining = voucher.RemainingAmount;
        voucher.Void(context.ActorId, request.Reason, now);
        db.GiftVoucherLedgerEntries.Add(
            GiftVoucherLedgerEntry.Void(
                context.ClinicId,
                voucher.Id,
                remaining,
                context.ActorId,
                now
            )
        );
        // The refund mirrors the issue income so the voucher nets to zero in the register.
        var refund = CashMovement.Create(
            context.ClinicId,
            CashMovementType.Expense,
            voucher.PaymentMethod,
            voucher.InitialAmount,
            $"Anulação de vale {voucher.Code}",
            context.ActorId,
            now,
            patientId: voucher.PatientId,
            giftVoucherId: voucher.Id,
            idempotencyKey: null,
            cashDate: day
        );
        db.CashMovements.Add(refund);
        Audit(context, "GiftVoucher.Voided", voucher.Id);
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new StaleVersionException();
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            // VoidedAt/Version is the concurrency token: two voids cannot both give the money back.
            throw new ConflictException("Este vale já foi anulado.");
        }

        return await ViewAsync(context.ClinicId, voucher.Id, ct);
    }

    private async Task<RedeemedGiftVoucher?> RedeemReplayAsync(
        Guid clinic,
        string key,
        Guid voucherId,
        decimal amount,
        string? normalizedRef,
        CancellationToken ct
    )
    {
        var entry = await db
            .GiftVoucherLedgerEntries.AsNoTracking()
            .Where(x =>
                x.ClinicId == clinic
                && x.IdempotencyKey == key
                && (
                    SessionOrganization == null
                    || EF.Property<Guid>(x, "OrganizationId") == SessionOrganization
                )
            )
            .Select(x => new
            {
                x.Kind,
                x.VoucherId,
                x.Delta,
                x.Reference,
            })
            .SingleOrDefaultAsync(ct);
        if (entry is null)
        {
            return null;
        }

        if (
            entry.Kind != GiftVoucherLedgerKind.Redeem
            || entry.VoucherId != voucherId
            || entry.Delta != -amount
            || (entry.Reference ?? "") != (normalizedRef ?? "")
        )
        {
            throw new ConflictException("Idempotency-Key já usada noutra operação.");
        }

        return new RedeemedGiftVoucher(await ViewAsync(clinic, voucherId, ct), true);
    }

    private async Task<IssuedGiftVoucher?> TryIssueReplayAsync(
        Guid clinic,
        string key,
        IssueGiftVoucherRequest request,
        CancellationToken ct
    )
    {
        var existing = await db
            .GiftVouchers.AsNoTracking()
            .SingleOrDefaultAsync(
                x =>
                    x.ClinicId == clinic
                    && x.IdempotencyKey == key
                    && (
                        SessionOrganization == null
                        || EF.Property<Guid>(x, "OrganizationId") == SessionOrganization
                    ),
                ct
            );
        if (existing is null)
        {
            return null;
        }

        EnsureSameIssue(existing, request);
        return new IssuedGiftVoucher(await ViewAsync(clinic, existing.Id, ct), true);
    }

    private static void EnsureSameIssue(GiftVoucher existing, IssueGiftVoucherRequest request)
    {
        var same =
            existing.InitialAmount == request.Amount
            && existing.PaymentMethod == request.PaymentMethod
            && existing.RecipientName
                == Rules.PlainText(request.RecipientName, GiftVoucher.MaxNameLength, "Nome do destinatário")
            && existing.BuyerName
                == Rules.PlainText(request.BuyerName, GiftVoucher.MaxNameLength, "Nome do comprador")
            && existing.Notes
                == Rules.PlainText(request.Notes, GiftVoucher.MaxNotesLength, "Notas", multiline: true)
            && existing.PatientId == request.PatientId;
        if (!same)
        {
            throw new ConflictException("Idempotency-Key já usada com dados diferentes.");
        }
    }

    private async Task<GiftVoucherView> ViewAsync(Guid clinic, Guid id, CancellationToken ct)
    {
        var voucher = await db
            .GiftVouchers.AsNoTracking()
            .SingleAsync(
                x =>
                    x.ClinicId == clinic
                    && x.Id == id
                    && (
                        SessionOrganization == null
                        || EF.Property<Guid>(x, "OrganizationId") == SessionOrganization
                    ),
                ct
            );
        var entries = await EntriesAsync(clinic, [id], ct);
        return View(voucher, entries.GetValueOrDefault(id) ?? [], clock.GetUtcNow());
    }

    private async Task<Dictionary<Guid, List<GiftVoucherLedgerEntry>>> EntriesAsync(
        Guid clinic,
        IReadOnlyCollection<Guid> voucherIds,
        CancellationToken ct
    )
    {
        if (voucherIds.Count == 0)
        {
            return [];
        }

        var entries = await db
            .GiftVoucherLedgerEntries.AsNoTracking()
            .Where(x =>
                x.ClinicId == clinic
                && voucherIds.Contains(x.VoucherId)
                && (
                    SessionOrganization == null
                    || EF.Property<Guid>(x, "OrganizationId") == SessionOrganization
                )
            )
            .OrderBy(x => x.OccurredAtUtc)
            .ThenBy(x => x.Id)
            .ToListAsync(ct);
        return entries.GroupBy(x => x.VoucherId).ToDictionary(x => x.Key, x => x.ToList());
    }

    private async Task EnsurePatientAsync(Guid organization, Guid? patientId, CancellationToken ct)
    {
        if (patientId is not { } patient)
        {
            return;
        }

        var state =
            await db
                .Patients.AsNoTracking()
                .Where(x => x.OrganizationId == organization && x.Id == patient)
                .Select(x => new
                {
                    x.Active,
                    x.IsArchived,
                    x.IsAnonymized,
                })
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        if (state.IsAnonymized)
        {
            throw new ConflictException("Não é possível emitir vales para um cliente anonimizado.");
        }

        if (!state.Active || state.IsArchived)
        {
            throw new ConflictException("Não é possível emitir vales para um cliente arquivado.");
        }
    }

    private async Task<DateOnly> ClinicDayAsync(Guid clinic, DateTimeOffset instant, CancellationToken ct)
    {
        var timeZoneId = await db
            .Clinics.AsNoTracking()
            .Where(x => x.Id == clinic)
            .Select(x => x.TimeZone)
            .SingleOrDefaultAsync(ct);
        return timeZoneId is null
            ? DateOnly.FromDateTime(instant.UtcDateTime)
            : CashRegisterCalculator.LocalDate(instant, TimeZoneInfo.FindSystemTimeZoneById(timeZoneId));
    }

    // The caller holds the cash-day lock shared with the close.
    private async Task EnsureDayOpenAsync(Guid clinic, DateOnly day, CancellationToken ct)
    {
        if (
            await db.CashClosures.AnyAsync(
                x => x.ClinicId == clinic && x.Date == day && x.ReopenedAt == null,
                ct
            )
        )
        {
            throw new ConflictException(
                "O fecho de caixa de hoje já foi feito. Peça a um administrador para o reabrir antes de continuar.",
                "GiftVoucherCashDayClosed"
            );
        }
    }

    private void Audit(ClinicContext context, string action, Guid resource) =>
        db.AuditEntries.Add(new(context.ClinicId, context.ActorId, action, resource, clock.GetUtcNow()));

    private static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    private static bool IsCodeViolation(DbUpdateException ex) =>
        ex.InnerException
            is PostgresException
            {
                SqlState: PostgresErrorCodes.UniqueViolation,
                ConstraintName: "IX_GiftVouchers_ClinicId_Code",
            };

    private static GiftVoucherView View(
        GiftVoucher voucher,
        IReadOnlyList<GiftVoucherLedgerEntry> entries,
        DateTimeOffset now
    ) =>
        new(
            voucher.Id,
            voucher.Code,
            voucher.InitialAmount,
            voucher.RemainingAmount,
            voucher.PaymentMethod,
            voucher.StatusAt(now),
            voucher.RecipientName,
            voucher.BuyerName,
            voucher.Notes,
            voucher.PatientId,
            voucher.IssuedAtUtc,
            voucher.ExpiresAtUtc,
            voucher.VoidedAtUtc,
            voucher.VoidReason,
            voucher.Version,
            entries
                .Select(x => new GiftVoucherLedgerEntryView(
                    x.Id,
                    x.Kind,
                    x.Delta,
                    x.BalanceAfter,
                    x.Reference,
                    x.ActorId,
                    x.OccurredAtUtc
                ))
                .ToList()
        );
}
