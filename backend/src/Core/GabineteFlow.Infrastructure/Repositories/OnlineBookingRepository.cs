using System.Data;
using System.Text.Json;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Persistence.Postgres;
using GabineteFlow.Scheduling.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed partial class OnlineBookingRepository(
    ApplicationDbContext db,
    ISlotRepository? slots = null,
    TimeProvider? clock = null
) : IOnlineBookingRepository
{
    private ISlotRepository Slots => slots ?? new SlotRepository(db, new AgendaAccessContext());

    private DateTimeOffset FreshNow(DateTimeOffset initial)
    {
        if (clock is null)
            return initial;
        var current = clock.GetUtcNow();
        return current > initial ? current : initial;
    }

    public async Task<OnlineBookingReceipt> ExecuteRequestAsync<TPrepared>(
        Guid clinic,
        string key,
        string hash,
        DateTimeOffset now,
        Func<Task<TPrepared>> prepare,
        Func<TPrepared, Task<OnlineBookingReceipt>> commit,
        CancellationToken ct
    )
    {
        // Fast path: replay an already-stored receipt without acquiring the clinic lock or searching slots.
        var existing = await ReplaySubmissionAsync(clinic, key, hash, ct);
        if (existing is not null)
            return existing;

        // Heavy read-only validation and slot search run outside the clinic-wide lock.
        var prepared = await prepare();
        db.ChangeTracker.Clear();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Serializes the per-clinic pending limit, per-phone limit and patient creation across API instances.
        await db.Database.AdvisoryLockAsync($"public-booking:{clinic}", ct);
        var replay = await ReplaySubmissionAsync(clinic, key, hash, ct);
        if (replay is not null)
            return replay;
        // After the idempotency lock, before any practitioner lock: a time-zone change cannot race the request.
        await AvailabilityRepository.LockClinicAsync(db, clinic, ct);
        await RequireActiveEstablishmentAsync(clinic, ct);
        if (await db.Appointments.CountAsync(x => x.ClinicId == clinic && x.PendingApproval, ct) >= 200)
        {
            // Sweep only a bounded mini-batch when the cap is reached instead of scanning on every submission.
            await ExpireAsync(db, clinic, now, ct, limit: 200);
            if (await db.Appointments.CountAsync(x => x.ClinicId == clinic && x.PendingApproval, ct) >= 200)
                throw new ConflictException(
                    "O gabinete tem muitos pedidos em análise. Contacte-o diretamente."
                );
        }
        var receipt = await commit(prepared);
        db.PublicBookingSubmissions.Add(new(clinic, key, hash, JsonSerializer.Serialize(receipt), now));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return receipt;
    }

    // Suspension lives in the admin schema on the same database and the leader's update holds
    // FOR UPDATE on the establishment row until commit. FOR SHARE here waits for that commit and
    // then sees the new state; concurrent public writers share the lock and never block each other.
    // A missing row belongs to a standalone clinic, which cannot be suspended; read errors propagate.
    private async Task RequireActiveEstablishmentAsync(Guid clinic, CancellationToken ct)
    {
        await using var admin = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(db.Database.GetDbConnection()).Options
        );
        if (db.Database.CurrentTransaction is { } transaction)
            await admin.Database.UseTransactionAsync(transaction.GetDbTransaction(), ct);
        var active = await admin
            .Establishments.AsNoTracking()
            .Where(x => x.Id == clinic)
            .ForShare()
            .Select(x => (bool?)x.Active)
            .SingleOrDefaultAsync(ct);
        if (active == false)
            throw new NotFoundException();
    }

    private async Task<OnlineBookingReceipt?> ReplaySubmissionAsync(
        Guid clinic,
        string key,
        string hash,
        CancellationToken ct
    )
    {
        var replay = await db
            .PublicBookingSubmissions.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ClinicId == clinic && x.Key == key, ct);
        if (replay is null)
            return null;
        if (replay.RequestHash != hash)
            throw new ConflictException("Idempotency-Key já usada com dados diferentes.");
        return JsonSerializer.Deserialize<OnlineBookingReceipt>(replay.ReceiptJson)!;
    }

    internal static async Task<int> ExpireAsync(
        ApplicationDbContext db,
        Guid? clinic,
        DateTimeOffset now,
        CancellationToken ct,
        int limit = 5000
    )
    {
        // Row locks must cover both the cancellation and its audit; another instance skips these rows.
        await using var transaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct)
            : null;
        var expired = await db
            .Appointments.AsNoTracking()
            .Where(x =>
                (clinic == null || x.ClinicId == clinic)
                && x.PendingApproval
                && (
                    x.ProposalStatus == AppointmentProposalStatus.Proposed
                        ? x.ProposalExpiresAt <= now
                        : x.OnlineRequestExpiresAt <= now
                )
            )
            .Select(x => new
            {
                x.Id,
                x.ClinicId,
                HasProposal = x.ProposalStatus == AppointmentProposalStatus.Proposed,
            })
            .Take(limit)
            .ForUpdateSkipLocked()
            .ToListAsync(ct);
        if (expired.Count == 0)
            return 0;
        var ids = expired.Select(x => x.Id).ToList();
        var cancelled = await db
            .Appointments.Where(x => ids.Contains(x.Id))
            .ExecuteUpdateAsync(
                set =>
                    set.SetProperty(x => x.PendingApproval, false)
                        .SetProperty(x => x.Status, AppointmentStatus.Cancelled)
                        .SetProperty(
                            x => x.ProposalStatus,
                            x =>
                                x.ProposalStatus == AppointmentProposalStatus.Proposed
                                    ? AppointmentProposalStatus.Expired
                                    : x.ProposalStatus
                        )
                        .SetProperty(x => x.Version, x => x.Version + 1),
                ct
            );
        db.AuditEntries.AddRange(
            expired.Select(x => new AuditEntry(
                x.ClinicId,
                "online-booking-expiry",
                x.HasProposal ? "Appointment.ProposalExpired" : "Appointment.OnlineExpired",
                x.Id,
                now
            ))
        );
        await db.SaveChangesAsync(ct);
        if (transaction is not null)
            await transaction.CommitAsync(ct);
        return cancelled;
    }
}
