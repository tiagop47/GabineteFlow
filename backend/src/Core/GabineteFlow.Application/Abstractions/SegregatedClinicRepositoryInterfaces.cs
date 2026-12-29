using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;

namespace GabineteFlow.Application.Abstractions;

/// <summary>
///     Repositório focado em definições do gabinete (workspace), serviços, profissionais e tipos de catálogo.
/// </summary>
public interface IWorkspaceCatalogRepository
{
    Task<Guid> GetOrganizationIdAsync(Guid clinic, CancellationToken ct);
    Task<WorkspaceView> GetWorkspaceAsync(Guid clinic, CancellationToken ct);

    Task<WorkspaceView> UpdateWorkspaceAsync(
        ClinicContext context,
        UpdateWorkspace request,
        CancellationToken ct
    );

    Task<PagedResult<ServiceView>> ServicesPageAsync(
        Guid clinic,
        string query,
        int page,
        int pageSize,
        bool? active,
        CancellationToken ct
    );

    Task<IReadOnlyList<ServiceView>> ListServicesAsync(Guid clinic, CancellationToken ct);
    Task AddServiceAsync(Service service, string actor, CancellationToken ct);

    Task<Service> UpdateServiceAsync(
        ClinicContext context,
        Guid id,
        UpdateService request,
        CancellationToken ct
    );

    Task<Service> SetServiceActiveAsync(
        ClinicContext context,
        Guid id,
        ChangeActive request,
        CancellationToken ct
    );

    Task<PagedResult<PractitionerView>> PractitionersPageAsync(
        Guid clinic,
        string query,
        int page,
        int pageSize,
        CancellationToken ct
    );

    Task<IReadOnlyList<PractitionerView>> ListPractitionersAsync(Guid clinic, CancellationToken ct);
    Task AddPractitionerAsync(Practitioner practitioner, string actor, CancellationToken ct);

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
}

/// <summary>
///     Repositório focado em pacientes, referências externas XD e histórico de marcações por paciente.
/// </summary>
public interface IPatientRepository
{
    Task<PagedResult<PatientView>> PatientsPageAsync(
        Guid clinic,
        string query,
        int page,
        int pageSize,
        CancellationToken ct,
        bool archived = false
    );

    Task<IReadOnlyList<PatientView>> SearchPatientsAsync(
        Guid clinic,
        string query,
        int page,
        CancellationToken ct
    );

    Task AddPatientAsync(
        Patient patient,
        ExternalCustomerReference? reference,
        ClinicContext context,
        CancellationToken ct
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

    Task<ExternalCustomerReference?> GetReferenceAsync(Guid clinic, Guid patient, CancellationToken ct);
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
}

/// <summary>
///     Repositório focado em movimentos de caixa, pagamentos de marcações e fechos de caixa.
/// </summary>
public interface ICashRegisterRepository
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

    Task<IReadOnlyList<CashMovementView>> ListCashMovementsAsync(
        Guid clinic,
        DateOnly date,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken ct
    );
}

/// <summary>
///     Repositório focado em notas clínicas, evoluções e pré-fichas clínicas.
/// </summary>
public interface IClinicalRecordsRepository
{
    Task<ClinicalRecord?> GetClinicalRecordAsync(Guid clinic, Guid id, CancellationToken ct);

    Task<IReadOnlyList<ClinicalRecordView>> ListClinicalRecordsByPatientAsync(
        Guid clinic,
        Guid patientId,
        bool includeConfidential,
        CancellationToken ct
    );

    Task<ClinicalRecord> AddClinicalRecordAsync(ClinicalRecord record, string actor, CancellationToken ct);

    Task<ClinicalRecord> AddIdempotentClinicalRecordAsync(
        ClinicContext context,
        string keyHash,
        string requestHash,
        Func<Task<ClinicalRecord>> create,
        CancellationToken ct
    );

    Task<ClinicalRecord> UpdateClinicalRecordAsync(ClinicalRecord record, string actor, CancellationToken ct);

    Task<IReadOnlyList<PatientPreIntakeExport>> ListPatientPreIntakesAsync(
        Guid clinic,
        Guid patientId,
        CancellationToken ct
    );
}

/// <summary>
///     Repositório focado em relatórios de atividade e snapshots de resumo diário.
/// </summary>
public interface IReportsRepository
{
    Task<ActivityReport> GetActivityReportAsync(
        Guid clinic,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken ct
    );

    Task<DailySummarySnapshot> GetDailySummarySnapshotAsync(
        Guid clinic,
        DateOnly date,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken ct
    );
}
