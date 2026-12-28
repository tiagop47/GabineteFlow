using System.Collections.Concurrent;

namespace GabineteFlow.Invoicing;

internal enum FiscalProviderOperation
{
    Insert,
    GetOne,
    Close,
    Search,
    DeleteDraft,
    Cancel,
}

internal sealed class SimulatedFiscalDocumentProvider : IFiscalDocumentProvider
{
    private readonly ConcurrentDictionary<long, ProviderDocument> documents = new();
    private readonly ConcurrentDictionary<FiscalProviderOperation, int> counts = new();
    private long nextId;

    public Func<
        FiscalProviderOperation,
        CancellationToken,
        Task<FiscalProviderOutcome?>
    >? Before { get; set; }
    public Func<FiscalProviderOperation, CancellationToken, Task<FiscalProviderOutcome?>>? After { get; set; }

    public int Count(FiscalProviderOperation operation) => counts.GetValueOrDefault(operation);

    public IReadOnlyCollection<ProviderDocument> Documents => documents.Values.ToArray();

    public async Task<FiscalProviderResult<long>> InsertDraftAsync(
        FiscalProviderScope scope,
        string reference,
        FiscalPayload payload,
        DateOnly date,
        CancellationToken ct
    ) =>
        await RunAsync(
            FiscalProviderOperation.Insert,
            () =>
            {
                if (!HasValidCreditReferences(scope, payload))
                    return new(FiscalProviderOutcome.ValidationRejected);
                var id = Interlocked.Increment(ref nextId);
                documents[id] = new(id, scope, reference, payload, ProviderDocumentStatus.Draft, date);
                return FiscalProviderResult<long>.Success(id);
            },
            ct
        );

    public Task<FiscalProviderResult<ProviderDocument>> GetOneAsync(
        FiscalProviderScope scope,
        long id,
        CancellationToken ct
    ) =>
        RunAsync(
            FiscalProviderOperation.GetOne,
            () => new FiscalProviderResult<ProviderDocument>(FiscalProviderOutcome.Success, Find(scope, id)),
            ct
        );

    public Task<FiscalProviderResult<bool>> CloseAsync(
        FiscalProviderScope scope,
        long authorizedDraftId,
        FiscalPayload payload,
        DateOnly date,
        CancellationToken ct
    ) =>
        RunAsync(
            FiscalProviderOperation.Close,
            () =>
            {
                var draft = Find(scope, authorizedDraftId);
                if (
                    draft is not { Status: ProviderDocumentStatus.Draft }
                    || !HasValidCreditReferences(scope, payload)
                )
                    return new(FiscalProviderOutcome.ValidationRejected);

                var issued = draft with
                {
                    Status = ProviderDocumentStatus.Issued,
                    Payload = payload,
                    Date = date,
                    Number = $"SIM/{draft.Id}",
                    Atcud = $"SIM-{draft.Id}",
                    ProductIds = payload.Lines.Select(_ => Interlocked.Increment(ref nextId)).ToArray(),
                };
                return documents.TryUpdate(draft.Id, issued, draft)
                    ? FiscalProviderResult<bool>.Success(true)
                    : new(FiscalProviderOutcome.ValidationRejected);
            },
            ct
        );

    public Task<FiscalProviderResult<IReadOnlyList<ProviderDocument>>> SearchAsync(
        FiscalProviderScope scope,
        string reference,
        CancellationToken ct
    ) =>
        RunAsync(
            FiscalProviderOperation.Search,
            () =>
                FiscalProviderResult<IReadOnlyList<ProviderDocument>>.Success(
                    documents.Values.Where(x => x.Scope == scope && x.Reference == reference).ToArray()
                ),
            ct
        );

    public Task<FiscalProviderResult<bool>> DeleteDraftAsync(
        FiscalProviderScope scope,
        long id,
        CancellationToken ct
    ) =>
        RunAsync(
            FiscalProviderOperation.DeleteDraft,
            () =>
            {
                var draft = Find(scope, id);
                return
                    draft is { Status: ProviderDocumentStatus.Draft } && documents.TryRemove(new(id, draft))
                    ? FiscalProviderResult<bool>.Success(true)
                    : new(FiscalProviderOutcome.ValidationRejected);
            },
            ct
        );

    public Task<FiscalProviderResult<bool>> CancelAsync(
        FiscalProviderScope scope,
        long id,
        CancellationToken ct
    ) =>
        RunAsync(
            FiscalProviderOperation.Cancel,
            () =>
            {
                var issued = Find(scope, id);
                return
                    issued is { Status: ProviderDocumentStatus.Issued }
                    && documents.TryUpdate(
                        id,
                        issued with
                        {
                            Status = ProviderDocumentStatus.Cancelled,
                        },
                        issued
                    )
                    ? FiscalProviderResult<bool>.Success(true)
                    : new(FiscalProviderOutcome.ValidationRejected);
            },
            ct
        );

    private bool HasValidCreditReferences(FiscalProviderScope scope, FiscalPayload payload)
    {
        if (payload.Type != FiscalDocumentType.CreditNote)
            return true;
        if (
            payload.PaymentMethod is not null
            || payload.RelatedProviderDocumentId is not long originalId
            || Find(scope, originalId)
                is not {
                    Status: ProviderDocumentStatus.Issued,
                    Payload.Type: FiscalDocumentType.InvoiceReceipt,
                    ProductIds: { Count: > 0 } originalProductIds
                }
            || payload.Lines.Length != originalProductIds.Count
        )
            return false;

        var seen = new HashSet<long>();
        for (var i = 0; i < payload.Lines.Length; i++)
        {
            if (
                payload.Lines[i].RelatedProviderDocumentProductId is not long relatedId
                || relatedId != originalProductIds[i]
                || !seen.Add(relatedId)
            )
                return false;
        }
        return true;
    }

    private ProviderDocument? Find(FiscalProviderScope scope, long id) =>
        documents.TryGetValue(id, out var document) && document.Scope == scope ? document : null;

    private async Task<FiscalProviderResult<T>> RunAsync<T>(
        FiscalProviderOperation operation,
        Func<FiscalProviderResult<T>> action,
        CancellationToken ct
    )
    {
        counts.AddOrUpdate(operation, 1, (_, count) => count + 1);
        var before = Before is null ? null : await Before(operation, ct);
        if (before is { } outcome && outcome != FiscalProviderOutcome.Success)
            return new(outcome);

        var result = action();
        var after = After is null ? null : await After(operation, ct);
        // Once the effect took place, only a lost response may replace the actual result.
        return after == FiscalProviderOutcome.Unknown ? new(FiscalProviderOutcome.Unknown) : result;
    }
}
