namespace GabineteFlow.Invoicing;

public enum FiscalProviderOutcome
{
    Success,
    ValidationRejected,
    NotAttempted,
    Unknown,
}

public enum ProviderDocumentStatus
{
    Draft,
    Issued,
    Cancelled,
}

public sealed record FiscalProviderResult<T>(
    FiscalProviderOutcome Outcome,
    T? Value = default,
    int? Code = null
)
{
    public static FiscalProviderResult<T> Success(T value)
    {
        return new FiscalProviderResult<T>(FiscalProviderOutcome.Success, value);
    }
}

public sealed record FiscalProviderScope(Guid ConnectionId, long CompanyId, long DocumentSetId);

public sealed record ProviderDocument(
    long Id,
    FiscalProviderScope Scope,
    string Reference,
    FiscalPayload Payload,
    ProviderDocumentStatus Status,
    DateOnly Date,
    string? Number = null,
    string? Atcud = null,
    IReadOnlyList<long>? ProductIds = null
);

public interface IFiscalDocumentProvider
{
    Task<FiscalProviderResult<long>> InsertDraftAsync(
        FiscalProviderScope scope,
        string reference,
        FiscalPayload payload,
        DateOnly date,
        CancellationToken ct
    );

    // A successful read with a null value confirms that the document does not exist.
    Task<FiscalProviderResult<ProviderDocument>> GetOneAsync(
        FiscalProviderScope scope,
        long id,
        CancellationToken ct
    );

    Task<FiscalProviderResult<bool>> CloseAsync(
        FiscalProviderScope scope,
        long authorizedDraftId,
        FiscalPayload payload,
        DateOnly date,
        CancellationToken ct
    );

    // The adapter must exhaust all pages in the fixed company and series.
    Task<FiscalProviderResult<IReadOnlyList<ProviderDocument>>> SearchAsync(
        FiscalProviderScope scope,
        string reference,
        CancellationToken ct
    );

    Task<FiscalProviderResult<bool>> DeleteDraftAsync(
        FiscalProviderScope scope,
        long id,
        CancellationToken ct
    );

    Task<FiscalProviderResult<bool>> CancelAsync(FiscalProviderScope scope, long id, CancellationToken ct);
}
