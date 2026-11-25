using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Scheduling.Abstractions;

namespace GabineteFlow.Application.Abstractions;

/// <summary>
/// Contrato do repositório operacional do GabineteFlow (Tenant Plane).
/// Implementa as consultas e mutações isoladas por gabinete (ClinicId),
/// garantindo integridade referencial, concorrência otimista, idempotência e registo de auditoria.
/// </summary>
public interface IClinicRepository : IAppointmentRepository
{
    Task<CashMovementView?> GetAppointmentPaymentAsync(Guid clinic, Guid appointment, CancellationToken ct);
    Task<CashClosure?> GetOpenCashClosureAsync(Guid clinic, DateOnly date, CancellationToken ct);
    Task AddCashClosureAsync(CashClosure closure, string actor, string alreadyClosed, CancellationToken ct);
    Task<(CashClosure Closure, CashRegisterSummary Summary)> CloseCashDayAsync(
        ClinicContext context,
        BlindCashCloseRequest request,
        DateTimeOffset closedAt,
        string alreadyClosed,
        CancellationToken ct
    );
    Task ReopenCashClosureAsync(
        ClinicContext context,
        DateOnly date,
        string reason,
        DateTimeOffset at,
        CancellationToken ct
    );
    Task<ActivityReport> GetActivityReportAsync(
        Guid clinic,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken ct
    );

    /// <summary>
    /// Raw rows of the daily summary (cash-day movements, their sales, appointment service names and
    /// pack-session consumes), read in one RepeatableRead snapshot like the activity report.
    /// </summary>
    Task<DailySummarySnapshot> GetDailySummarySnapshotAsync(
        Guid clinic,
        DateOnly date,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken ct
    );
    Task<Guid> GetOrganizationIdAsync(Guid clinic, CancellationToken ct);
    Task<bool> HasXdReferenceAsync(Guid organizationId, Guid patientId, CancellationToken ct);
    Task<PagedResult<PatientAppointmentHistoryItem>> PatientAppointmentHistoryAsync(
        Guid clinic,
        Guid patient,
        int page,
        int pageSize,
        CancellationToken ct
    );

    /// <summary>Establishments of the same organization where the caller may read cross-clinic history.</summary>
    Task<IReadOnlyList<Guid>> AuthorizedHistoryClinicsAsync(
        Guid clinic,
        CancellationToken ct,
        bool clinical = false
    );
    Task<Patient> UpdatePatientAsync(
        ClinicContext context,
        Guid id,
        UpdatePatient request,
        CancellationToken ct
    );
    Task<Patient> SetPatientActiveAsync(
        ClinicContext context,
        Guid id,
        ChangeActive request,
        CancellationToken ct
    );
    Task<Service> UpdateServiceAsync(
        ClinicContext context,
        Guid id,
        UpdateService request,
        CancellationToken ct
    );

    /// <summary>Activates or deactivates a service of this clinic; existing appointments are untouched.</summary>
    Task<Service> SetServiceActiveAsync(
        ClinicContext context,
        Guid id,
        ChangeActive request,
        CancellationToken ct
    );
    Task<Practitioner> UpdatePractitionerAsync(
        ClinicContext context,
        Guid id,
        UpdatePractitioner request,
        CancellationToken ct
    );
    Task<IReadOnlyList<CatalogTypeView>> ListCatalogTypesAsync(Guid clinic, CancellationToken ct);
    Task AddCatalogTypeAsync(CatalogType type, string actor, CancellationToken ct);
    Task<CatalogType> UpdateCatalogTypeAsync(
        ClinicContext context,
        Guid id,
        UpdateCatalogType request,
        CancellationToken ct
    );
    Task<CatalogType> SetCatalogTypeActiveAsync(
        ClinicContext context,
        Guid id,
        ChangeActive request,
        CancellationToken ct
    );

    // =========================================================================
    // Paginação Operacional
    // =========================================================================

    /// <summary>
    /// Consulta paginada de pacientes da organização do gabinete autorizado, com ordenação estável por nome e ID.
    /// </summary>
    /// <param name="clinic">Identificador único do gabinete.</param>
    /// <param name="query">Termo de pesquisa (nome, NIF, telefone).</param>
    /// <param name="page">Número da página (1-based).</param>
    /// <param name="pageSize">Quantidade de registos por página.</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Página de entidades <see cref="Patient"/>.</returns>
    Task<PagedResult<PatientView>> PatientsPageAsync(
        Guid clinic,
        string query,
        int page,
        int pageSize,
        CancellationToken ct,
        bool archived = false
    );

    /// <summary>
    /// Consulta paginada do catálogo de serviços do gabinete.
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="query">Termo de filtro por nome do serviço.</param>
    /// <param name="page">Número da página.</param>
    /// <param name="pageSize">Quantidade de registos por página.</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <param name="active">Estado pedido; null devolve ativos e inativos.</param>
    /// <returns>Página de entidades <see cref="Service"/>.</returns>
    Task<PagedResult<ServiceView>> ServicesPageAsync(
        Guid clinic,
        string query,
        int page,
        int pageSize,
        bool? active,
        CancellationToken ct
    );

    /// <summary>
    /// Consulta paginada dos profissionais de saúde do gabinete.
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="query">Termo de filtro por nome do profissional.</param>
    /// <param name="page">Número da página.</param>
    /// <param name="pageSize">Quantidade de registos por página.</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Página de entidades <see cref="Practitioner"/>.</returns>
    Task<PagedResult<PractitionerView>> PractitionersPageAsync(
        Guid clinic,
        string query,
        int page,
        int pageSize,
        CancellationToken ct
    );

    // =========================================================================
    // Definições do Gabinete (Workspace)
    // =========================================================================

    /// <summary>
    /// Obtém as definições do gabinete (nome e fuso horário).
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Projeção <see cref="WorkspaceView"/> com os dados atuais.</returns>
    Task<WorkspaceView> GetWorkspaceAsync(Guid clinic, CancellationToken ct);

    /// <summary>
    /// Atualiza as definições do gabinete e regista a auditoria correspondente.
    /// </summary>
    /// <param name="context">Contexto da clínica com o utilizador autor.</param>
    /// <param name="request">Novos dados de workspace.</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Projeção do workspace atualizado.</returns>
    Task<WorkspaceView> UpdateWorkspaceAsync(
        ClinicContext context,
        UpdateWorkspace request,
        CancellationToken ct
    );

    // =========================================================================
    // Pacientes e Ligações Externas XD
    // =========================================================================

    /// <summary>
    /// Executa uma pesquisa rápida por nome, telefone ou NIF para preenchimento de seletores.
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="query">Termo de pesquisa.</param>
    /// <param name="page">Página pretendida.</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Lista de pacientes encontrados.</returns>
    Task<IReadOnlyList<PatientView>> SearchPatientsAsync(
        Guid clinic,
        string query,
        int page,
        CancellationToken ct
    );

    /// <summary>
    /// Persiste um novo paciente, opcionalmente com referência externa ao cliente XD e entrada de auditoria.
    /// </summary>
    /// <param name="patient">Entidade paciente a adicionar.</param>
    /// <param name="reference">Referência opcional para vínculo com cliente XD.</param>
    /// <param name="actor">Identificador do utilizador que realizou a ação.</param>
    /// <param name="ct">Token de cancelamento.</param>
    Task AddPatientAsync(
        Patient patient,
        ExternalCustomerReference? reference,
        ClinicContext context,
        CancellationToken ct
    );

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
    /// Obtém a referência externa XD associada a um paciente local.
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="patient">Identificador do paciente.</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Entidade <see cref="ExternalCustomerReference"/> se existir, ou <c>null</c>.</returns>
    Task<ExternalCustomerReference?> GetReferenceAsync(Guid clinic, Guid patient, CancellationToken ct);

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

    // =========================================================================
    // Serviços e Tratamentos
    // =========================================================================

    /// <summary>
    /// Lista todos os serviços ativos de um gabinete.
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Coleção de serviços registados.</returns>
    Task<IReadOnlyList<ServiceView>> ListServicesAsync(Guid clinic, CancellationToken ct);

    /// <summary>
    /// Adiciona um novo serviço ao catálogo do gabinete e regista a auditoria correspondente.
    /// </summary>
    /// <param name="service">Entidade do serviço a persistir.</param>
    /// <param name="actor">Utilizador autor da criação.</param>
    /// <param name="ct">Token de cancelamento.</param>
    Task AddServiceAsync(Service service, string actor, CancellationToken ct);

    // =========================================================================
    // Profissionais de Saúde
    // =========================================================================

    /// <summary>
    /// Lista todos os profissionais de saúde ativos do gabinete.
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Lista de profissionais registados.</returns>
    Task<IReadOnlyList<PractitionerView>> ListPractitionersAsync(Guid clinic, CancellationToken ct);

    /// <summary>
    /// Adiciona um novo profissional de saúde ao gabinete com registo de auditoria.
    /// </summary>
    /// <param name="practitioner">Entidade do profissional a adicionar.</param>
    /// <param name="actor">Utilizador autor da criação.</param>
    /// <param name="ct">Token de cancelamento.</param>
    Task AddPractitionerAsync(Practitioner practitioner, string actor, CancellationToken ct);

    // =========================================================================
    // Agenda e Marcações de Consultas
    // =========================================================================

    // =========================================================================
    // Movimentos de Caixa e POS
    // =========================================================================

    /// <summary>
    /// Persiste um movimento financeiro na folha de caixa do dia (entrada ou saída) e gera auditoria.
    /// </summary>
    /// <param name="context">Contexto da clínica executora.</param>
    /// <param name="movement">Entidade do movimento de caixa.</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Projeção <see cref="CashMovementView"/> do movimento registado.</returns>
    Task<CashMovementView> AddCashMovementAsync(
        ClinicContext context,
        CashMovement movement,
        CancellationToken ct
    );

    Task<CreatedCashMovement> AddCashMovementWithIdempotencyAsync(
        ClinicContext context,
        CashMovement movement,
        CancellationToken ct
    );

    /// <summary>
    /// Lista todos os movimentos de caixa de um gabinete num dia civil local,
    /// otimizado com projeção direta em SQL (LEFT JOIN) para máxima performance.
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="date">Dia de caixa.</param>
    /// <param name="from">Início UTC do dia (inclusivo).</param>
    /// <param name="to">Início UTC do dia seguinte (exclusivo).</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Lista de movimentos com dados da consulta e paciente associados.</returns>
    Task<IReadOnlyList<CashMovementView>> ListCashMovementsAsync(
        Guid clinic,
        DateOnly date,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken ct
    );

    // =========================================================================
    // Prontuário Clínico & Evoluções
    // =========================================================================

    /// <summary>
    /// Obtém uma nota clínica ou evolução pelo seu identificador.
    /// </summary>
    Task<ClinicalRecord?> GetClinicalRecordAsync(Guid clinic, Guid id, CancellationToken ct);

    /// <summary>
    /// Lista o histórico e linha do tempo de notas clínicas de um paciente.
    /// </summary>
    Task<IReadOnlyList<ClinicalRecordView>> ListClinicalRecordsByPatientAsync(
        Guid clinic,
        Guid patientId,
        bool includeConfidential,
        CancellationToken ct
    );

    /// <summary>
    /// Adiciona uma nova nota clínica ou registo de evolução ao prontuário do paciente.
    /// </summary>
    Task<ClinicalRecord> AddClinicalRecordAsync(ClinicalRecord record, string actor, CancellationToken ct);

    Task<ClinicalRecord> AddIdempotentClinicalRecordAsync(
        ClinicContext context,
        string keyHash,
        string requestHash,
        Func<Task<ClinicalRecord>> create,
        CancellationToken ct
    );

    /// <summary>
    /// Atualiza uma nota clínica existente e regista auditoria da alteração.
    /// </summary>
    Task<ClinicalRecord> UpdateClinicalRecordAsync(ClinicalRecord record, string actor, CancellationToken ct);

    /// <summary>
    /// Lista as pré-fichas clínicas do paciente nos gabinetes que o operador pode ler clinicamente.
    /// </summary>
    Task<IReadOnlyList<PatientPreIntakeExport>> ListPatientPreIntakesAsync(
        Guid clinic,
        Guid patientId,
        CancellationToken ct
    );
}
