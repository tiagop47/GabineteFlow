using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;

namespace GabineteFlow.Application.Abstractions;

/// <summary>Persistence of links between patients and XD customers, XD contact sync state and the sync lease.</summary>
public interface IXdCustomerLinkRepository
{
    /// <summary>XD customer ids already linked to a patient of this clinic on this connection.</summary>
    Task<IReadOnlySet<int>> GetLinkedCustomerIdsAsync(Guid clinic, Guid connectionId, CancellationToken ct);

    /// <summary>Same as the ids, by customer key (compared case-insensitively).</summary>
    Task<IReadOnlySet<string>> GetLinkedCustomerKeysAsync(
        Guid clinic,
        Guid connectionId,
        CancellationToken ct
    );

    /// <summary>Inserts patients and their XD references in one transaction: all or none.</summary>
    Task AddPatientsBatchAsync(
        IReadOnlyList<(Patient patient, ExternalCustomerReference reference)> items,
        string actor,
        CancellationToken ct
    );

    /// <summary>
    ///     Links a patient to an XD customer. Repeating the same link is a no-op; a patient already linked to
    ///     another customer, or a customer already linked elsewhere, throws <c>ConflictException</c>.
    /// </summary>
    Task LinkCustomerAsync(ExternalCustomerReference reference, string actor, CancellationToken ct);

    /// <summary>Links many patients in one write: nothing here may depend on the number of links.</summary>
    Task LinkCustomersAsync(
        IReadOnlyCollection<ExternalCustomerReference> references,
        string actor,
        CancellationToken ct
    );

    Task<IReadOnlyList<XdMatchCandidate>> GetXdMatchCandidatesAsync(Guid clinic, CancellationToken ct);

    /// <summary>Active patients linked on this connection, with their contact state, in a fixed number of reads.</summary>
    Task<IReadOnlyList<XdContactLink>> GetXdContactLinksAsync(
        Guid clinic,
        Guid connectionId,
        CancellationToken ct
    );

    Task SaveXdContactStatesAsync(IReadOnlyCollection<XdContactState> states, CancellationToken ct);

    /// <summary>
    ///     Copies a value from the XD to the record, with its state, unless reception changed the record
    ///     meanwhile; then nothing is saved and the next pass decides again.
    /// </summary>
    Task<bool> ApplyXdContactAsync(
        ClinicContext context,
        Guid patientId,
        XdContactField field,
        string? expectedAppValue,
        string value,
        XdContactState state,
        CancellationToken ct
    );

    Task AuditXdContactWriteAsync(
        ClinicContext context,
        Guid patientId,
        XdContactField field,
        CancellationToken ct
    );

    Task<IReadOnlyList<XdContactIssueView>> XdContactIssuesAsync(Guid clinic, CancellationToken ct);

    Task ResolveXdContactIssueAsync(ClinicContext context, Guid id, bool useXd, CancellationToken ct);

    Task ResolveXdContactIssueAsync(
        ClinicContext context,
        Guid id,
        bool useXd,
        int? version,
        CancellationToken ct
    );

    /// <summary>Takes the sync lease for the connection; false while another owner holds it.</summary>
    Task<bool> TryAcquireXdSyncLeaseAsync(
        Guid organizationId,
        Guid connectionId,
        string ownerId,
        TimeSpan duration,
        CancellationToken ct
    );

    Task ReleaseXdSyncLeaseAsync(
        Guid organizationId,
        Guid connectionId,
        string ownerId,
        CancellationToken ct
    );

    Task<PagedResult<PatientView>> PatientsNotInXdAsync(
        Guid clinic,
        Guid connectionId,
        int page,
        int pageSize,
        CancellationToken ct
    );

    /// <summary>XD customers of this connection whose patient was anonymized: never import or link them.</summary>
    Task<IReadOnlySet<int>> GetErasedCustomerIdsAsync(Guid clinic, Guid connectionId, CancellationToken ct);
}
