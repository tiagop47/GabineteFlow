using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Persistence.Postgres;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Invoicing;

internal sealed partial class FiscalProcessor
{
    private Task<FiscalProviderResult<ProviderDocument>> GetOneAsync(Work work, long id, CancellationToken ct)
    {
        return CallAsync(() => provider!.GetOneAsync(work.Document.Scope, id, ct), ct);
    }

    private Task<FiscalProviderResult<IReadOnlyList<ProviderDocument>>> SearchAsync(
        FiscalDocument doc,
        string reference,
        CancellationToken ct
    )
    {
        return CallAsync(() => provider!.SearchAsync(doc.Scope, reference, ct), ct);
    }

    private static ProviderDocument[] Candidates(
        FiscalDocument doc,
        string reference,
        IReadOnlyList<ProviderDocument> documents
    )
    {
        return documents
            .Where(x => x.Scope == doc.Scope && x.Reference == reference)
            .DistinctBy(x => x.Id)
            .ToArray();
    }

    private async Task FindDraftAsync(Work work, CancellationToken ct)
    {
        var doc = work.Document;
        var reference = work.Attempt.Reference;
        var search = await SearchAsync(doc, reference, ct);
        if (search.Outcome != FiscalProviderOutcome.Success || search.Value is null)
        {
            await FinishBackedOffAsync(work, "DraftSearchUnavailable", ct);
            return;
        }

        var matches = Candidates(doc, reference, search.Value);
        if (matches.Length == 0)
        {
            var configuration = await Db.Set<InvoicingSettings>()
                .AsNoTracking()
                .SingleAsync(x => x.OrganizationId == doc.OrganizationId, ct);
            await UpdateAsync(
                work,
                (locked, attempt) =>
                {
                    if (Now - (attempt.SendStartedAt ?? attempt.ClaimedAt) >= LeaseDuration)
                    {
                        attempt.EmptySearchAt = Now;
                        if (configuration.AutomaticRedraft && !locked.VoidRequested)
                        {
                            Abandon(locked, attempt, Actor, null);
                            return Task.CompletedTask;
                        }
                    }

                    Next(locked, attempt, FiscalState.DraftUnknown, "DraftSearchEmpty", Backoff(locked));
                    return Task.CompletedTask;
                },
                ct
            );
            return;
        }

        if (matches.Length != 1)
        {
            await FinishAsync(work, FiscalState.Review, "MultipleDrafts", ct);
            return;
        }

        var candidate = await GetOneAsync(work, matches[0].Id, ct);
        if (candidate.Outcome != FiscalProviderOutcome.Success || candidate.Value is null)
        {
            await FinishBackedOffAsync(work, "DraftReadUnavailable", ct);
            return;
        }

        if (
            candidate.Value.Id != matches[0].Id
            || candidate.Value.Status != ProviderDocumentStatus.Draft
            || !doc.Matches(candidate.Value, reference)
        )
        {
            await FinishAsync(work, FiscalState.Review, "DraftMismatch", ct);
            return;
        }

        await UpdateAsync(
            work,
            (locked, attempt) =>
            {
                Authorize(locked, attempt, candidate.Value.Id);
                return Task.CompletedTask;
            },
            ct
        );
    }

    // The F4 resolve endpoint must enforce the leader capability before calling this method.
    internal async Task RequestRedraftAsync(
        Guid organization,
        Guid clinic,
        Guid id,
        long version,
        string actor,
        string reason,
        CancellationToken ct
    )
    {
        var auditReason = Domain.Rules.Text(reason, 500, "Motivo");
        var auditActor = Domain.Rules.Text(actor, 450, "Operador");
        Db.ChangeTracker.Clear();
        await using var tx = await Db.Database.BeginTransactionAsync(ct);
        var doc =
            await Db.Set<FiscalDocument>()
                .Where(x => x.OrganizationId == organization && x.ClinicId == clinic && x.Id == id)
                .ForUpdate()
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        if (doc.Version != version)
        {
            throw new StaleVersionException();
        }

        if (
            doc.State != FiscalState.DraftUnknown
            || doc.VoidRequested
            || doc.CloseUncertain
            || doc.LeaseUntil > Now
            || !await IsLicensedAsync(organization, ct)
            || !await CanSendAsync(doc, ct)
        )
        {
            throw new ConflictException("A intenção de faturação não pode ser repetida.");
        }

        var attempt = await LoadAttemptAsync(doc, ct);
        if (attempt.EmptySearchAt is null)
        {
            throw new ConflictException("Aguarde a reconciliação do rascunho.");
        }

        Abandon(doc, attempt, auditActor, auditReason);
        await Db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private void Abandon(FiscalDocument doc, FiscalDocumentAttempt attempt, string actor, string? reason)
    {
        attempt.AbandonedAt = Now;
        attempt.LeaseUntil = doc.LeaseUntil = null;
        doc.AuthorizedDraftId = null;
        doc.NextRunAt = Now;
        doc.NextOrphanCheckAt = Now.AddMinutes(1);
        doc.BackoffStep = 0;
        FiscalPlanner.Transition(Db, doc, FiscalState.Pending, "DraftAttemptAbandoned", Now, actor, reason);
    }

    private async Task VerifyAndCloseAsync(Work work, CancellationToken ct)
    {
        var id = work.Document.AuthorizedDraftId!.Value;
        var result = await GetOneAsync(work, id, ct);
        if (result.Outcome != FiscalProviderOutcome.Success)
        {
            await FinishBackedOffAsync(work, "DraftReadUnavailable", ct);
            return;
        }

        var draft = result.Value;
        var send = false;
        var remove = false;
        var closing = await UpdateAsync(
            work,
            async (doc, attempt) =>
            {
                if (!await CanSendAsync(doc, ct) || !await IsLicensedAsync(doc.OrganizationId, ct))
                {
                    Next(doc, attempt, doc.State, "ProcessingPaused");
                    return;
                }

                if (draft is null && doc.VoidRequested)
                {
                    Next(doc, attempt, FiscalState.Cancelled, "DraftAbsent");
                    return;
                }

                if (
                    draft is null
                    || draft.Id != id
                    || draft.Status != ProviderDocumentStatus.Draft
                    || !doc.Identifies(draft, attempt.Reference)
                )
                {
                    Next(doc, attempt, FiscalState.Review, "DraftMismatch");
                    return;
                }

                if (doc.VoidRequested)
                {
                    remove = true;
                    return;
                }

                if (!doc.Matches(draft, attempt.Reference))
                {
                    Next(doc, attempt, FiscalState.Review, "DraftMismatch");
                    return;
                }

                if (!await HasValidCreditLineCorrespondenceAsync(doc, ct))
                {
                    Next(doc, attempt, FiscalState.Review, "CreditReferenceMismatch");
                    return;
                }

                doc.CloseStartedAt = attempt.CloseSendStartedAt = Now;
                FiscalPlanner.Transition(Db, doc, FiscalState.Closing, "CloseStarted", Now);
                send = true;
            },
            ct
        );

        if (closing is null)
        {
            return;
        }

        if (remove)
        {
            var delete = await CallAsync(
                () => provider!.DeleteDraftAsync(closing.Document.Scope, id, ct),
                ct
            );
            if (delete.Outcome == FiscalProviderOutcome.Success && delete.Value)
            {
                await FinishAsync(closing, FiscalState.Cancelled, "DraftDeleted", ct);
            }
            else
            {
                await FinishBackedOffAsync(closing, "DraftDeleteUnconfirmed", ct);
            }

            return;
        }

        if (!send)
        {
            return;
        }

        var current = closing.Document;
        var closed = await CallAsync(
            () =>
                provider!.CloseAsync(
                    current.Scope,
                    id,
                    current.Payload,
                    current.LocalDate(current.CloseStartedAt!.Value),
                    ct
                ),
            ct
        );
        switch (closed.Outcome)
        {
            case FiscalProviderOutcome.ValidationRejected:
                await UpdateAsync(
                    closing,
                    (doc, attempt) =>
                    {
                        Record(attempt, closed);
                        Next(doc, attempt, FiscalState.Review, "CloseRejected");
                        return Task.CompletedTask;
                    },
                    ct
                );
                break;
            case FiscalProviderOutcome.NotAttempted:
                await UpdateAsync(
                    closing,
                    (doc, attempt) =>
                    {
                        Record(attempt, closed);
                        Next(doc, attempt, FiscalState.Drafted, "CloseNotAttempted", Backoff(doc));
                        return Task.CompletedTask;
                    },
                    ct
                );
                break;
            case FiscalProviderOutcome.Success when closed.Value:
                await ReconcileCloseAsync(closing, ct);
                break;
            default:
                await DeferCloseAsync(closing, false, "CloseUnknown", ct);
                break;
        }
    }

    private async Task ReconcileCloseAsync(Work work, CancellationToken ct)
    {
        var doc = work.Document;
        var id = doc.AuthorizedDraftId!.Value;
        var result = await GetOneAsync(work, id, ct);
        if (result.Outcome != FiscalProviderOutcome.Success)
        {
            await DeferCloseAsync(work, false, "CloseReadUnavailable", ct);
            return;
        }

        var remote = result.Value;
        if (
            remote is null
            || remote.Id != id
            || !doc.Matches(remote, work.Attempt.Reference)
            || remote.Status == ProviderDocumentStatus.Cancelled
        )
        {
            await DeferCloseAsync(work, true, "CloseMismatch", ct);
            return;
        }

        if (remote.Status == ProviderDocumentStatus.Draft)
        {
            await DeferCloseAsync(work, false, "CloseStillDraft", ct);
            return;
        }

        if (
            remote.Status != ProviderDocumentStatus.Issued
            || remote.Date != doc.LocalDate(doc.CloseStartedAt!.Value)
            || string.IsNullOrWhiteSpace(remote.Number)
            || string.IsNullOrWhiteSpace(remote.Atcud)
            || remote.ProductIds is null
            || remote.ProductIds.Count != doc.Payload.Lines.Length
            || remote.ProductIds.Any(x => x <= 0)
            || remote.ProductIds.Distinct().Count() != remote.ProductIds.Count
        )
        {
            await DeferCloseAsync(work, true, "IssuedDetailsMismatch", ct);
            return;
        }

        await UpdateAsync(
            work,
            async (locked, attempt) =>
            {
                var lines = await Db.Set<FiscalDocumentLine>()
                    .Where(x => x.FiscalDocumentId == locked.Id)
                    .OrderBy(x => x.Position)
                    .ToListAsync(ct);
                if (lines.Count != remote.ProductIds.Count)
                {
                    throw new InvalidOperationException(
                        "The saved fiscal lines do not match the fiscal payload."
                    );
                }

                for (var i = 0; i < lines.Count; i++)
                {
                    lines[i].ProviderDocumentProductId = remote.ProductIds[i];
                }

                Record(attempt, FiscalProviderResult<bool>.Success(true));
                locked.IssuedAt = Now;
                locked.EmissionDate = remote.Date;
                locked.ProviderDocumentId = id;
                locked.Number = remote.Number;
                locked.Atcud = remote.Atcud;
                locked.CloseUncertain = false;
                Next(
                    locked,
                    attempt,
                    locked.DuplicateDetected ? FiscalState.Review : FiscalState.Issued,
                    "IssueConfirmed"
                );
                if (locked.VoidRequested && !locked.DuplicateDetected)
                {
                    FiscalPlanner.AddCredit(Db, locked, lines, Now, Actor);
                }
            },
            ct
        );
    }

    private async Task<bool> HasValidCreditLineCorrespondenceAsync(FiscalDocument doc, CancellationToken ct)
    {
        if (doc.DocumentType != FiscalDocumentType.CreditNote)
        {
            return true;
        }

        if (!doc.HasValidCreditPayload() || doc.RelatedDocumentId is not Guid relatedId)
        {
            return false;
        }

        var original = await Db.Set<FiscalDocument>()
            .AsNoTracking()
            .Where(x => x.OrganizationId == doc.OrganizationId && x.Id == relatedId)
            .Select(x => new { x.ProviderDocumentId })
            .SingleOrDefaultAsync(ct);
        var payload = doc.Payload;
        if (
            original is not { ProviderDocumentId: > 0 }
            || original.ProviderDocumentId != payload.RelatedProviderDocumentId
        )
        {
            return false;
        }

        var originalLines = await Db.Set<FiscalDocumentLine>()
            .AsNoTracking()
            .Where(x => x.FiscalDocumentId == relatedId)
            .OrderBy(x => x.Position)
            .ToListAsync(ct);
        if (originalLines.Count != payload.Lines.Length)
        {
            return false;
        }

        for (var i = 0; i < payload.Lines.Length; i++)
        {
            var stored = originalLines[i];
            var line = payload.Lines[i];
            if (
                stored.Position != i + 1
                || stored.ProviderDocumentProductId != line.RelatedProviderDocumentProductId
                || !FiscalDocument.MatchesLine(line, stored)
            )
            {
                return false;
            }
        }

        return true;
    }

    private Task<Work?> DeferCloseAsync(Work work, bool review, string code, CancellationToken ct)
    {
        return UpdateAsync(
            work,
            (doc, attempt) =>
            {
                Record(attempt, new FiscalProviderResult<bool>(FiscalProviderOutcome.Unknown));
                doc.CloseUncertain = true;
                var needsReview =
                    review || doc.State == FiscalState.Review || Now - doc.CloseStartedAt >= CloseReviewAfter;
                var remainingMinutes = Math.Max(
                    1,
                    (int)Math.Ceiling((doc.CloseStartedAt!.Value + CloseReviewAfter - Now).TotalMinutes)
                );
                var delay = Backoff(doc);
                Next(
                    doc,
                    attempt,
                    needsReview ? FiscalState.Review : FiscalState.CloseUnknown,
                    code,
                    needsReview ? delay : Math.Min(delay, remainingMinutes)
                );
                return Task.CompletedTask;
            },
            ct
        );
    }

    private Task<Work?> FinishBackedOffAsync(Work work, string code, CancellationToken ct)
    {
        return UpdateAsync(
            work,
            (doc, attempt) =>
            {
                Next(doc, attempt, doc.State, code, Backoff(doc));
                return Task.CompletedTask;
            },
            ct
        );
    }

    private async Task ReconcileOrphansAsync(Work work, CancellationToken ct)
    {
        var doc = work.Document;
        var abandoned = await Db.Set<FiscalDocumentAttempt>()
            .AsNoTracking()
            .Where(x => x.FiscalDocumentId == doc.Id && x.AbandonedAt != null)
            .Select(x => new
            {
                x.Reference,
                x.AttemptNumber,
                x.OrphanDraftIds,
            })
            .ToListAsync(ct);

        var duplicate = false;
        foreach (var item in abandoned)
        {
            var reference = item.Reference;
            var search = await SearchAsync(doc, reference, ct);
            var known = item.OrphanDraftIds;
            if (search.Outcome == FiscalProviderOutcome.Success && search.Value is not null)
            {
                var ids = known.Union(Candidates(doc, reference, search.Value).Select(x => x.Id)).ToArray();
                if (ids.Length != known.Length)
                {
                    var recorded = await UpdateAsync(
                        work,
                        async (locked, _) =>
                        {
                            var orphan = await Db.Set<FiscalDocumentAttempt>()
                                .SingleAsync(
                                    x =>
                                        x.FiscalDocumentId == locked.Id
                                        && x.AttemptNumber == item.AttemptNumber,
                                    ct
                                );
                            orphan.OrphanDraftIds = ids;
                        },
                        ct
                    );
                    if (recorded is null)
                    {
                        return;
                    }

                    known = ids;
                }
            }

            var remaining = new List<long>();
            foreach (var id in known)
            {
                if (id == doc.AuthorizedDraftId)
                {
                    duplicate = true;
                    continue;
                }

                var result = await GetOneAsync(work, id, ct);
                var remote = result.Value;
                if (result.Outcome == FiscalProviderOutcome.Success && remote is null)
                {
                    continue;
                }

                remaining.Add(id);
                if (
                    result.Outcome != FiscalProviderOutcome.Success
                    || remote is null
                    || remote.Id != id
                    || remote.Reference != reference
                    || remote.Scope != doc.Scope
                )
                {
                    continue;
                }

                if (remote.Status == ProviderDocumentStatus.Issued)
                {
                    duplicate = true;
                }
                else if (
                    remote.Status == ProviderDocumentStatus.Draft
                    && doc.LeaseUntil > Now
                    && await CanSendAsync(doc, ct)
                    && await IsLicensedAsync(doc.OrganizationId, ct)
                )
                {
                    // Keep the ID until getOne confirms removal, including after an unknown response.
                    await CallAsync(() => provider!.DeleteDraftAsync(doc.Scope, remote.Id, ct), ct);
                }
            }

            if (remaining.Count != known.Length)
            {
                var confirmed = await UpdateAsync(
                    work,
                    async (locked, _) =>
                    {
                        var orphan = await Db.Set<FiscalDocumentAttempt>()
                            .SingleAsync(
                                x => x.FiscalDocumentId == locked.Id && x.AttemptNumber == item.AttemptNumber,
                                ct
                            );
                        orphan.OrphanDraftIds = remaining.ToArray();
                    },
                    ct
                );
                if (confirmed is null)
                {
                    return;
                }
            }
        }

        await UpdateAsync(
            work,
            (locked, attempt) =>
            {
                // Keep checking abandoned references: an empty result never proves that a late write cannot arrive.
                locked.NextOrphanCheckAt = Now.AddMinutes(5);
                locked.LeaseUntil = attempt.LeaseUntil = null;
                if (duplicate && !locked.DuplicateDetected)
                {
                    locked.DuplicateDetected = true;
                    FiscalPlanner.Transition(Db, locked, FiscalState.Review, "OrphanAlreadyIssued", Now);
                }

                return Task.CompletedTask;
            },
            ct
        );
    }
}
