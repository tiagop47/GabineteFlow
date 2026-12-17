using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;

namespace GabineteFlow.Application.Abstractions;

/// <summary>Persistence of the links between local patients and XD customers, contact sync state and the sync lease.</summary>
public interface IXdCustomerLinkRepository
{
    /// <summary>
    /// Obtém o conjunto de IDs numéricos de clientes XD já vinculados a pacientes deste gabinete.
    /// Utilizado para evitar importações em duplicado.
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="connectionId">Identificador da ligação XD.</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Conjunto de IDs de clientes já vinculados.</returns>
    Task<IReadOnlySet<int>> GetLinkedCustomerIdsAsync(Guid clinic, Guid connectionId, CancellationToken ct);

    /// <summary>
    /// Obtém o conjunto de chaves textuais de clientes XD já vinculados.
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="connectionId">Identificador da ligação XD.</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Conjunto de chaves de clientes já vinculados.</returns>
    Task<IReadOnlySet<string>> GetLinkedCustomerKeysAsync(
        Guid clinic,
        Guid connectionId,
        CancellationToken ct
    );

    /// <summary>
    /// Insere múltiplos pacientes e respetivas referências externas em lote (batch insert transacional).
    /// </summary>
    /// <param name="items">Lista de pares contendo paciente e referência externa.</param>
    /// <param name="actor">Identificador do utilizador executor.</param>
    /// <param name="ct">Token de cancelamento.</param>
    Task AddPatientsBatchAsync(
        IReadOnlyList<(Patient patient, ExternalCustomerReference reference)> items,
        string actor,
        CancellationToken ct
    );

    /// <summary>
    /// Cria ou atualiza o vínculo de um paciente local a um cliente externo do XD.
    /// </summary>
    /// <param name="reference">Referência com identificadores locais e remotos.</param>
    /// <param name="actor">Identificador do utilizador executor.</param>
    /// <param name="ct">Token de cancelamento.</param>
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

    /// <summary>Copies a value from the XD to the record, with its state, unless reception changed the record
    /// meanwhile; then nothing is saved and the next pass decides again.</summary>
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
