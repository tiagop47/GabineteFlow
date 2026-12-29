using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using GabineteFlow.Domain.Enums;

namespace GabineteFlow.Invoicing;

public enum FiscalSource
{
    Sale,
    CashMovement,
}

public enum FiscalAction
{
    Issue,
    Credit,
    Cancel,
}

public enum FiscalState
{
    Pending,
    Blocked,
    Drafting,
    DraftUnknown,
    Drafted,
    Closing,
    CloseUnknown,
    Review,
    Issued,
    Failed,
    Cancelled,
}

public enum FiscalDocumentType
{
    InvoiceReceipt,
    CreditNote,
}

public interface IFiscalHistory;

public sealed class InvoicingSettings : IFiscalHistory
{
    public Guid OrganizationId { get; init; }
    public bool Active { get; set; }
    public bool Paused { get; set; }
    public bool AutomaticRedraft { get; set; }
    public Guid ConnectionId { get; set; }
    public long ProviderCompanyId { get; set; }
    public long DocumentSetId { get; set; }

    internal bool Ready => Active && ConnectionId != Guid.Empty && ProviderCompanyId > 0 && DocumentSetId > 0;
}

public sealed class FiscalDocument : IFiscalHistory
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid OrganizationId { get; init; }
    public Guid ClinicId { get; init; }
    public FiscalSource SourceType { get; init; }
    public Guid SourceId { get; init; }
    public FiscalAction Action { get; init; }
    public Guid? RelatedDocumentId { get; init; }
    public int Revision { get; init; } = 1;
    public Guid ConnectionId { get; init; }
    public long ProviderCompanyId { get; init; }
    public long DocumentSetId { get; init; }
    public FiscalDocumentType DocumentType { get; init; }
    public DateOnly FactDate { get; init; }
    public DateOnly PaymentDate { get; init; }
    public DateOnly? EmissionDate { get; internal set; }
    public string TimeZone { get; init; } = "Europe/Lisbon";
    public string PayloadJson { get; init; } = "{}";
    public string PayloadHash { get; init; } = "";
    public decimal Total { get; init; }
    public FiscalState State { get; internal set; }
    public long Version { get; internal set; } = 1;
    public bool VoidRequested { get; internal set; }
    public bool CloseUncertain { get; internal set; }
    public bool DuplicateDetected { get; internal set; }
    public long? AuthorizedDraftId { get; internal set; }
    public long? ProviderDocumentId { get; internal set; }
    public string? Number { get; internal set; }
    public string? Atcud { get; internal set; }
    public DateTimeOffset? IssuedAt { get; internal set; }
    public Guid? LeaseId { get; internal set; }
    public DateTimeOffset? LeaseUntil { get; internal set; }
    public DateTimeOffset NextRunAt { get; internal set; }
    public DateTimeOffset? CloseStartedAt { get; internal set; }
    public int BackoffStep { get; internal set; }
    public int ActiveAttemptNumber { get; internal set; }
    public DateTimeOffset? NextOrphanCheckAt { get; internal set; }

    internal FiscalProviderScope Scope => new(ConnectionId, ProviderCompanyId, DocumentSetId);
    internal FiscalPayload Payload => JsonSerializer.Deserialize<FiscalPayload>(PayloadJson)!;

    internal DateOnly LocalDate(DateTimeOffset utc)
    {
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(utc, TimeZone).DateTime);
    }

    internal static string Hash(FiscalPayload payload)
    {
        return Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload)))
        );
    }

    // Drafts keep the hash of the shape they were stored with: without the line reference (before credit
    // notes) or with it written as null (credit notes until 12/12/2026); jsonb storage rules out hashing the text.
    // A corrupted payload without lines is rejected instead of failing while it is rewritten for hashing.
    private bool HasIntactPayload(FiscalPayload payload)
    {
        return payload.Lines is not null
            && (PayloadHash == Hash(payload) || PayloadHash == HashWithNullLineReferences(payload));
    }

    private static string HashWithNullLineReferences(FiscalPayload payload)
    {
        var node = JsonSerializer.SerializeToNode(payload)!;
        foreach (var line in node["Lines"]!.AsArray())
        {
            var fields = line!.AsObject();
            if (!fields.ContainsKey(nameof(FiscalPayloadLine.RelatedProviderDocumentProductId)))
            {
                fields[nameof(FiscalPayloadLine.RelatedProviderDocumentProductId)] = null;
            }
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(node.ToJsonString())));
    }

    internal bool Identifies(ProviderDocument document, string reference)
    {
        return document.Id > 0 && document.Scope == Scope && document.Reference == reference;
    }

    internal bool Matches(ProviderDocument document, string reference)
    {
        var payload = Payload;
        var remote = document.Payload;
        return Identifies(document, reference)
            && HasIntactPayload(payload)
            && payload.Type == remote.Type
            && payload.PaymentMethod == remote.PaymentMethod
            && payload.Total == remote.Total
            && payload.RelatedProviderDocumentId == remote.RelatedProviderDocumentId
            && payload.Lines.SequenceEqual(remote.Lines);
    }

    internal bool HasValidCreditPayload()
    {
        if (DocumentType != FiscalDocumentType.CreditNote)
        {
            return true;
        }

        var payload = Payload;
        return payload.Type == FiscalDocumentType.CreditNote
            && payload.PaymentMethod is null
            && payload.RelatedProviderDocumentId is > 0
            && payload.Lines.Length > 0
            && payload.Lines.All(x => x.RelatedProviderDocumentProductId is > 0)
            && payload.Lines.Select(x => x.RelatedProviderDocumentProductId!.Value).Distinct().Count()
                == payload.Lines.Length;
    }

    internal static bool MatchesLine(FiscalPayloadLine payloadLine, FiscalDocumentLine storedLine)
    {
        return payloadLine.Designation == storedLine.Designation
            && payloadLine.Quantity == storedLine.Quantity
            && payloadLine.NetPrice == storedLine.NetPrice
            && payloadLine.TaxRate == storedLine.TaxRate
            && payloadLine.ExemptionReason == storedLine.ExemptionReason
            && payloadLine.Total == storedLine.Total;
    }

    internal FiscalState RequestVoid()
    {
        VoidRequested = true;
        return State is FiscalState.Pending or FiscalState.Blocked or FiscalState.Failed
            ? FiscalState.Cancelled
            : State;
    }
}

public sealed class FiscalDocumentLine : IFiscalHistory
{
    public Guid FiscalDocumentId { get; init; }
    public int Position { get; init; }
    public string Designation { get; init; } = "";
    public decimal Quantity { get; init; }
    public decimal NetPrice { get; init; }
    public decimal? TaxRate { get; init; }
    public string? ExemptionReason { get; init; }
    public decimal Total { get; init; }
    public long? ProviderDocumentProductId { get; internal set; }
}

public sealed class FiscalDocumentAttempt : IFiscalHistory
{
    public Guid FiscalDocumentId { get; init; }
    public int AttemptNumber { get; init; }
    public string Reference { get; init; } = $"GF-{Guid.NewGuid():N}";
    public long? ProviderDraftId { get; internal set; }
    public DateTimeOffset ClaimedAt { get; internal set; }
    public DateTimeOffset? LeaseUntil { get; internal set; }
    public DateTimeOffset? SendStartedAt { get; internal set; }
    public DateTimeOffset? CloseSendStartedAt { get; internal set; }
    public DateTimeOffset? AbandonedAt { get; internal set; }
    public DateTimeOffset? EmptySearchAt { get; internal set; }
    public long[] OrphanDraftIds { get; internal set; } = [];
    public FiscalProviderOutcome? Result { get; internal set; }
    public int? ErrorCode { get; internal set; }
}

public sealed class FiscalDocumentEvent : IFiscalHistory
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid FiscalDocumentId { get; init; }
    public FiscalState? PreviousState { get; init; }
    public FiscalState State { get; init; }
    public string Code { get; init; } = "";
    public string Actor { get; init; } = "";
    public string? Reason { get; init; }
    public DateTimeOffset OccurredAt { get; init; }
}

public sealed record FiscalPayload(
    FiscalDocumentType Type,
    decimal Total,
    PaymentMethod? PaymentMethod,
    FiscalPayloadLine[] Lines,
    long? RelatedProviderDocumentId = null
);

public sealed record FiscalPayloadLine(
    string Designation,
    decimal Quantity,
    decimal NetPrice,
    decimal? TaxRate,
    string? ExemptionReason,
    decimal Total,
    // Omitted when null so payloads stored before credit notes keep their hash (see HasIntactPayload).
    [property: JsonIgnore(
        Condition = JsonIgnoreCondition.WhenWritingNull
    )] long? RelatedProviderDocumentProductId = null
);
