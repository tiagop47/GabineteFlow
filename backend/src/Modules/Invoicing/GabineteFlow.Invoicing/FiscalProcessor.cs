using GabineteFlow.Domain.Commercial;
using GabineteFlow.Persistence.Postgres;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Invoicing;

internal sealed partial class FiscalProcessor(
    IInvoicingDatabase database,
    IInvoicingLicensing modules,
    TimeProvider clock,
    IFiscalDocumentProvider? provider = null
)
{
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan CloseReviewAfter = TimeSpan.FromMinutes(30);
    private static readonly int[] BackoffMinutes = [1, 4, 16, 64];
    private DbContext Db => database.Context;
    private DateTimeOffset Now => clock.GetUtcNow();
    private const string Actor = "Invoicing";

    private sealed record Work(FiscalDocument Document, FiscalDocumentAttempt Attempt, bool OrphansOnly);

    internal async Task<bool> ProcessOneAsync(CancellationToken ct)
    {
        if (provider is null)
        {
            return false;
        }

        var settings = await Db.Set<InvoicingSettings>()
            .AsNoTracking()
            .Where(x => x.Active && !x.Paused)
            .ToListAsync(ct);
        foreach (var setting in settings.Where(x => x.Ready))
        {
            if (await IsLicensedAsync(setting.OrganizationId, ct) && await ProcessCompanyAsync(setting, ct))
            {
                return true;
            }
        }

        return false;
    }

    private async Task<bool> ProcessCompanyAsync(InvoicingSettings settings, CancellationToken ct)
    {
        // Session lock spans provider I/O; no open transaction or business row lock spans that I/O.
        var key = $"invoicing-company:{settings.ProviderCompanyId}";
        await Db.Database.OpenConnectionAsync(ct);
        var locked = false;
        try
        {
            locked = await Db
                .Database.SqlQuery<bool>(
                    $"SELECT pg_try_advisory_lock(hashtextextended({key}, 0)) AS \"Value\""
                )
                .SingleAsync(ct);
            if (!locked)
            {
                return false;
            }

            var work = await ClaimAsync(settings, ct);
            if (work is null)
            {
                return false;
            }

            if (work.OrphansOnly)
            {
                await ReconcileOrphansAsync(work, ct);
            }
            else
            {
                await ProcessAsync(work, ct);
            }

            return true;
        }
        finally
        {
            try
            {
                if (locked)
                {
                    await Db.Database.ExecuteSqlInterpolatedAsync(
                        $"SELECT pg_advisory_unlock(hashtextextended({key}, 0))",
                        CancellationToken.None
                    );
                }
            }
            finally
            {
                await Db.Database.CloseConnectionAsync();
            }
        }
    }

    private Task<bool> IsLicensedAsync(Guid organization, CancellationToken ct)
    {
        return modules.HasModuleAsync(organization, ModuleCatalog.Invoicing, ct);
    }

    private Task<bool> CanSendAsync(FiscalDocument document, CancellationToken ct)
    {
        return Db.Set<InvoicingSettings>()
            .AnyAsync(
                x =>
                    x.OrganizationId == document.OrganizationId
                    && x.Active
                    && !x.Paused
                    && x.ConnectionId == document.ConnectionId
                    && x.ProviderCompanyId == document.ProviderCompanyId
                    && x.DocumentSetId == document.DocumentSetId,
                ct
            );
    }

    private static bool IsDue(FiscalDocument document, DateTimeOffset now)
    {
        return document.NextRunAt <= now
            && (
                document.State
                    is FiscalState.Pending
                        or FiscalState.Drafting
                        or FiscalState.DraftUnknown
                        or FiscalState.Drafted
                        or FiscalState.Closing
                        or FiscalState.CloseUnknown
                || (document.State == FiscalState.Review && document.CloseUncertain)
            );
    }

    private async Task<Work?> ClaimAsync(InvoicingSettings settings, CancellationToken ct)
    {
        Db.ChangeTracker.Clear();
        var now = Now;
        await using var tx = await Db.Database.BeginTransactionAsync(ct);
        var document = await Db.Set<FiscalDocument>()
            .Where(x =>
                x.OrganizationId == settings.OrganizationId
                && x.ConnectionId == settings.ConnectionId
                && x.ProviderCompanyId == settings.ProviderCompanyId
                && x.DocumentSetId == settings.DocumentSetId
                && (x.LeaseUntil == null || x.LeaseUntil <= now)
                && (
                    (
                        x.NextRunAt <= now
                        && (
                            x.State == FiscalState.Pending
                            || x.State == FiscalState.Drafting
                            || x.State == FiscalState.DraftUnknown
                            || x.State == FiscalState.Drafted
                            || x.State == FiscalState.Closing
                            || x.State == FiscalState.CloseUnknown
                            || (x.State == FiscalState.Review && x.CloseUncertain)
                        )
                    )
                    || x.NextOrphanCheckAt <= now
                )
            )
            .OrderBy(x => x.NextRunAt)
            .ThenBy(x => x.Id)
            .ForUpdateSkipLocked()
            .FirstOrDefaultAsync(ct);
        if (document is null || !await CanSendAsync(document, ct))
        {
            return null;
        }

        var orphansOnly =
            !IsDue(document, now)
            || (
                document.NextOrphanCheckAt <= now
                && document.State is not (FiscalState.Drafting or FiscalState.Closing)
            );
        var state = document.State;
        FiscalDocumentAttempt? expired = null;
        var undispatched = false;
        var missingAttempt = false;
        if (state == FiscalState.Drafting)
        {
            // SendStartedAt commits before the provider call, so a missing stamp proves nothing was sent:
            // the expired claim can retry or cancel instead of searching for a draft that cannot exist.
            // A missing attempt row proves nothing either way: fail closed to Review for a manual check.
            expired = await Db.Set<FiscalDocumentAttempt>()
                .SingleOrDefaultAsync(
                    x =>
                        x.FiscalDocumentId == document.Id
                        && x.AttemptNumber == document.ActiveAttemptNumber,
                    ct
                );
            if (expired is null)
            {
                missingAttempt = true;
                state = FiscalState.Review;
            }
            else
            {
                undispatched = expired.SendStartedAt is null;
                state = undispatched
                    ? document.VoidRequested ? FiscalState.Cancelled : FiscalState.Pending
                    : FiscalState.DraftUnknown;
            }
        }
        else if (state == FiscalState.Closing)
        {
            state = FiscalState.CloseUnknown;
            document.CloseUncertain = true;
        }

        var expiredWrite = state != document.State;
        if (expiredWrite)
        {
            FiscalPlanner.Transition(Db, document, state, "LeaseExpired", now);
        }

        if (missingAttempt)
        {
            // No attempt survives to search or fence updates; stop polling orphans and leave it to a leader.
            document.LeaseUntil = null;
            document.NextOrphanCheckAt = null;
            await Db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return null;
        }

        FiscalDocumentAttempt attempt;
        if (!orphansOnly && state == FiscalState.Pending)
        {
            if (expired is not null)
            {
                Record(expired, new FiscalProviderResult<bool>(FiscalProviderOutcome.NotAttempted));
            }

            attempt = new FiscalDocumentAttempt
            {
                FiscalDocumentId = document.Id,
                AttemptNumber = ++document.ActiveAttemptNumber,
                ClaimedAt = now,
            };
            Db.Add(attempt);
            FiscalPlanner.Transition(Db, document, FiscalState.Drafting, "AttemptClaimed", now);
        }
        else
        {
            attempt = await LoadAttemptAsync(document, ct);
            if (expiredWrite)
            {
                Record(
                    attempt,
                    new FiscalProviderResult<bool>(
                        undispatched ? FiscalProviderOutcome.NotAttempted : FiscalProviderOutcome.Unknown
                    )
                );
            }
        }

        document.LeaseUntil = now + LeaseDuration;
        document.Version++;
        document.LeaseId = Guid.NewGuid();
        attempt.LeaseUntil = document.LeaseUntil;
        await Db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new Work(document, attempt, orphansOnly);
    }

    private Task<FiscalDocumentAttempt> LoadAttemptAsync(FiscalDocument doc, CancellationToken ct)
    {
        return Db.Set<FiscalDocumentAttempt>()
            .SingleAsync(x => x.FiscalDocumentId == doc.Id && x.AttemptNumber == doc.ActiveAttemptNumber, ct);
    }

    // Every result is fenced by state, attempt and lease under the same row lock as a business void.
    // EF includes Version in the UPDATE predicate. A void may increment Version without revoking the lease.
    private async Task<Work?> UpdateAsync(
        Work work,
        Func<FiscalDocument, FiscalDocumentAttempt, Task> update,
        CancellationToken ct
    )
    {
        Db.ChangeTracker.Clear();
        await using var tx = await Db.Database.BeginTransactionAsync(ct);
        var doc = await Db.Set<FiscalDocument>()
            .Where(x =>
                x.OrganizationId == work.Document.OrganizationId
                && x.ClinicId == work.Document.ClinicId
                && x.Id == work.Document.Id
                && x.State == work.Document.State
                && x.LeaseId == work.Document.LeaseId
                && x.LeaseUntil == work.Document.LeaseUntil
                && x.ActiveAttemptNumber == work.Attempt.AttemptNumber
            )
            .ForUpdate()
            .SingleOrDefaultAsync(ct);
        if (doc is null || doc.LeaseUntil <= Now)
        {
            return null;
        }

        var attempt = await LoadAttemptAsync(doc, ct);
        doc.Version++;
        await update(doc, attempt);
        await Db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new Work(doc, attempt, work.OrphansOnly);
    }

    private Task<Work?> FinishAsync(Work work, FiscalState state, string code, CancellationToken ct)
    {
        return UpdateAsync(
            work,
            (doc, attempt) =>
            {
                Next(doc, attempt, state, code);
                return Task.CompletedTask;
            },
            ct
        );
    }

    private void Next(
        FiscalDocument doc,
        FiscalDocumentAttempt attempt,
        FiscalState state,
        string code,
        int waitMinutes = 0
    )
    {
        doc.LeaseUntil = attempt.LeaseUntil = null;
        doc.NextRunAt = Now.AddMinutes(waitMinutes);
        FiscalPlanner.Transition(Db, doc, state, code, Now);
    }

    private static async Task<FiscalProviderResult<T>> CallAsync<T>(
        Func<Task<FiscalProviderResult<T>>> call,
        CancellationToken ct
    )
    {
        try
        {
            return await call();
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return new FiscalProviderResult<T>(FiscalProviderOutcome.Unknown);
        }
    }

    private async Task ProcessAsync(Work work, CancellationToken ct)
    {
        switch (work.Document.State)
        {
            case FiscalState.Drafting:
                await InsertAsync(work, ct);
                break;
            case FiscalState.DraftUnknown:
                await FindDraftAsync(work, ct);
                break;
            case FiscalState.Drafted:
                await VerifyAndCloseAsync(work, ct);
                break;
            case FiscalState.CloseUnknown:
            case FiscalState.Review when work.Document.CloseUncertain:
                await ReconcileCloseAsync(work, ct);
                break;
        }
    }

    private async Task InsertAsync(Work work, CancellationToken ct)
    {
        var maySend = false;
        var started = await UpdateAsync(
            work,
            async (doc, attempt) =>
            {
                if (
                    doc.VoidRequested
                    || !await CanSendAsync(doc, ct)
                    || !await IsLicensedAsync(doc.OrganizationId, ct)
                )
                {
                    Next(
                        doc,
                        attempt,
                        doc.VoidRequested ? FiscalState.Cancelled : FiscalState.Pending,
                        "DraftNotSent"
                    );
                    return;
                }

                attempt.SendStartedAt = Now;
                maySend = true;
            },
            ct
        );
        if (started is null || !maySend)
        {
            return;
        }

        var doc = started.Document;
        var result = await CallAsync(
            () =>
                provider!.InsertDraftAsync(
                    doc.Scope,
                    started.Attempt.Reference,
                    doc.Payload,
                    doc.LocalDate(started.Attempt.SendStartedAt!.Value),
                    ct
                ),
            ct
        );
        await UpdateAsync(
            started,
            (locked, attempt) =>
            {
                Record(attempt, result);
                switch (result.Outcome)
                {
                    case FiscalProviderOutcome.Success when result.Value > 0:
                        Authorize(locked, attempt, result.Value);
                        break;
                    case FiscalProviderOutcome.ValidationRejected:
                        Next(
                            locked,
                            attempt,
                            locked.VoidRequested ? FiscalState.Cancelled : FiscalState.Failed,
                            "DraftRejected"
                        );
                        break;
                    case FiscalProviderOutcome.NotAttempted:
                        Next(
                            locked,
                            attempt,
                            locked.VoidRequested ? FiscalState.Cancelled : FiscalState.Pending,
                            "DraftNotAttempted",
                            Backoff(locked)
                        );
                        break;
                    default:
                        Next(locked, attempt, FiscalState.DraftUnknown, "DraftUnknown", 1);
                        break;
                }

                return Task.CompletedTask;
            },
            ct
        );
    }

    private static void Record<T>(FiscalDocumentAttempt attempt, FiscalProviderResult<T> result)
    {
        attempt.Result = result.Outcome;
        attempt.ErrorCode = result.Code;
    }

    private static int Backoff(FiscalDocument doc)
    {
        var index = Math.Min(doc.BackoffStep, BackoffMinutes.Length - 1);
        doc.BackoffStep = Math.Min(index + 1, BackoffMinutes.Length - 1);
        return BackoffMinutes[index];
    }

    private void Authorize(FiscalDocument doc, FiscalDocumentAttempt attempt, long providerId)
    {
        doc.AuthorizedDraftId = attempt.ProviderDraftId = providerId;
        doc.BackoffStep = 0;
        Next(doc, attempt, FiscalState.Drafted, "DraftIdentified");
    }
}
