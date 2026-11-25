using System.ComponentModel.DataAnnotations;
using GabineteFlow.Domain.Entities;

namespace GabineteFlow.Application.Dtos;

public sealed record XdSyncResult(
    int Imported,
    int TotalExisting,
    int TotalXd,
    int Linked = 0,
    int NeedsReview = 0,
    int WithoutMobile = 0,
    int ContactsUpdated = 0,
    int ContactsWritten = 0,
    int ContactIssues = 0
);

/// <summary>What importing would do, without writing anything.</summary>
public sealed record XdSyncPreview(
    int ToImport,
    int ToLink,
    int NeedsReview,
    int AlreadyLinked,
    int TotalXd,
    int WithoutMobile,
    int AppOnly,
    int ContactsToUpdate,
    int ContactsToWrite,
    bool ContactWriteEnabled,
    string PlanToken
);

public sealed record ConfirmXdSync(
    [property: Required, StringLength(64, MinimumLength = 64)] string PlanToken
);

public sealed record XdMatchCandidate(
    Guid PatientId,
    string? TaxNumber,
    string? Phone,
    bool Active,
    bool Linked,
    string? Email = null
);

/// <summary>A linked patient with what is needed to compare contacts. States are detached copies.</summary>
public sealed record XdContactLink(
    Guid ReferenceId,
    Guid PatientId,
    int CustomerId,
    string CustomerKey,
    string? Phone,
    string? Email,
    IReadOnlyList<XdContactState> States
);

public sealed record XdContactIssueView(
    Guid Id,
    Guid PatientId,
    string PatientName,
    XdContactField Field,
    XdContactIssue Issue,
    string? AppValue,
    string? XdValue,
    int Version = 1
);

public sealed record ResolveXdContactIssue(bool UseXd, int? Version = null);

public enum XdContactWriteOutcome
{
    Written,
    Changed,
    NotWritable,
}

public sealed record XdContactWriteResult(XdContactWriteOutcome Outcome, string? Stamp = null);
