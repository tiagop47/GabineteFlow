using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Enums;

namespace GabineteFlow.Application.Abstractions;

/// <summary>Segregated ISP contract for clinic workspace settings and catalog management (services, practitioners, types).</summary>
public interface IWorkspaceCatalogApplicationService
{
    Task<WorkspaceView> GetWorkspaceAsync(Guid clinic, CancellationToken ct);

    Task<WorkspaceView> UpdateWorkspaceAsync(
        ClinicContext context,
        UpdateWorkspace request,
        CancellationToken ct
    );

    Task<PagedResult<ServiceView>> ServicesPageAsync(
        Guid clinic,
        string? query,
        int page,
        int pageSize,
        string? status,
        CancellationToken ct
    );

    Task<IReadOnlyList<ServiceView>> ListServicesAsync(Guid clinic, CancellationToken ct);
    Task<ServiceView> CreateServiceAsync(ClinicContext context, CreateService request, CancellationToken ct);

    Task<ServiceView> UpdateServiceAsync(
        ClinicContext context,
        Guid id,
        UpdateService request,
        CancellationToken ct
    );

    Task<ServiceView> SetServiceActiveAsync(
        ClinicContext context,
        Guid id,
        ChangeActive request,
        CancellationToken ct
    );

    Task<PagedResult<PractitionerView>> PractitionersPageAsync(
        Guid clinic,
        string? query,
        int page,
        int pageSize,
        CancellationToken ct
    );

    Task<IReadOnlyList<PractitionerView>> ListPractitionersAsync(Guid clinic, CancellationToken ct);

    Task<PractitionerView> CreatePractitionerAsync(
        ClinicContext context,
        CreatePractitioner request,
        CancellationToken ct
    );

    Task<PractitionerView> UpdatePractitionerAsync(
        ClinicContext context,
        Guid id,
        UpdatePractitioner request,
        CancellationToken ct
    );

    Task<IReadOnlyList<CatalogTypeView>> ListCatalogTypesAsync(Guid clinic, CancellationToken ct);

    Task<CatalogTypeView> CreateCatalogTypeAsync(
        ClinicContext context,
        CreateCatalogType request,
        CancellationToken ct
    );

    Task<CatalogTypeView> UpdateCatalogTypeAsync(
        ClinicContext context,
        Guid id,
        UpdateCatalogType request,
        CancellationToken ct
    );

    Task<CatalogTypeView> SetCatalogTypeActiveAsync(
        ClinicContext context,
        Guid id,
        ChangeActive request,
        CancellationToken ct
    );
}

/// <summary>Segregated ISP contract for patient registry and cross-clinic patient history reads.</summary>
public interface IPatientApplicationService
{
    Task<PagedResult<PatientView>> PatientsPageAsync(
        Guid clinic,
        string? query,
        int page,
        int pageSize,
        CancellationToken ct,
        bool archived = false
    );

    Task<PatientView> GetPatientAsync(Guid clinic, Guid id, CancellationToken ct);

    Task<IReadOnlyList<PatientView>> SearchPatientsAsync(
        Guid clinic,
        string? query,
        int? page,
        CancellationToken ct
    );

    Task<PatientView> CreatePatientAsync(ClinicContext context, CreatePatient request, CancellationToken ct);

    Task<PatientView> UpdatePatientAsync(
        ClinicContext context,
        Guid id,
        UpdatePatient request,
        CancellationToken ct
    );

    Task<PatientView> SetPatientActiveAsync(
        ClinicContext context,
        Guid id,
        ChangeActive request,
        CancellationToken ct
    );

    Task<PagedResult<PatientAppointmentHistoryItem>> PatientAppointmentHistoryAsync(
        Guid clinic,
        Guid patient,
        int page,
        int pageSize,
        CancellationToken ct
    );

    Task<IReadOnlyList<PatientPreIntakeExport>> ListPatientPreIntakesAsync(
        Guid clinic,
        Guid patientId,
        CancellationToken ct
    );

    Task<IReadOnlyList<Guid>> AuthorizedHistoryClinicsAsync(
        Guid clinic,
        CancellationToken ct,
        bool clinical = false
    );
}

/// <summary>Segregated ISP contract for XD ERP customer discovery, linking, sync and contact conflict resolution.</summary>
public interface IXdCustomerApplicationService
{
    XdCapabilities GetXdCapabilities();
    Task<IReadOnlyList<XdCustomer>> SearchXdCustomersAsync(string query, int? afterId, CancellationToken ct);
    Task<IReadOnlyList<XdEmployee>> GetXdEmployeesAsync(CancellationToken ct);
    Task<PatientView> ImportPatientAsync(ClinicContext context, int customerId, CancellationToken ct);
    Task LinkPatientAsync(ClinicContext context, Guid patientId, int customerId, CancellationToken ct);

    Task<XdSyncResult> SyncAllXdCustomersAsync(
        ClinicContext context,
        CancellationToken ct,
        string? planToken = null
    );

    Task<XdSyncPreview> PreviewXdSyncAsync(ClinicContext context, CancellationToken ct);

    Task<PagedResult<PatientView>> PatientsNotInXdAsync(
        ClinicContext context,
        int page,
        int pageSize,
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
}

/// <summary>Segregated ISP contract for appointment scheduling, lifecycle transitions and attendance.</summary>
public interface IAppointmentApplicationService
{
    Task<AppointmentSeriesPreviewResponse> PreviewSeriesAsync(
        ClinicContext context,
        PreviewAppointmentSeriesRequest request,
        CancellationToken ct
    );

    Task<CreatedAppointmentSeries> ScheduleSeriesAsync(
        ClinicContext context,
        ScheduleAppointmentSeriesRequest request,
        string key,
        CancellationToken ct
    );

    Task<CreatedAppointment> ScheduleAsync(
        ClinicContext context,
        ScheduleAppointment request,
        string key,
        CancellationToken ct
    );

    Task<AppointmentDetails> GetAppointmentAsync(Guid clinic, Guid id, bool enrich, CancellationToken ct);

    Task<AppointmentView> SettleFreeAppointmentAsync(
        ClinicContext context,
        Guid id,
        int version,
        CancellationToken ct
    );

    Task<AppointmentView> TransitionAsync(
        ClinicContext context,
        Guid id,
        int version,
        AppointmentStatus target,
        CancellationToken ct
    );

    Task<AppointmentView> RescheduleAsync(
        ClinicContext context,
        Guid id,
        int version,
        RescheduleAppointment request,
        CancellationToken ct
    );

    Task<IReadOnlyList<AppointmentView>> ListAppointmentsAsync(
        Guid clinic,
        string from,
        string to,
        Guid? patient,
        CancellationToken ct
    );

    Task<AppointmentView> AuthorizeClinicalAccessAsync(
        ClinicContext context,
        Guid id,
        int version,
        CancellationToken ct
    );

    Task<AppointmentView> RecordAttendanceAsync(
        ClinicContext context,
        Guid id,
        int version,
        string state,
        bool arrivalOnly,
        CancellationToken ct
    );
}

/// <summary>Segregated ISP contract for daily cash register movements, reconciliation and blind closures.</summary>
public interface ICashRegisterApplicationService
{
    Task<CashMovementView> AddCashMovementAsync(
        ClinicContext context,
        CreateCashMovement request,
        CancellationToken ct
    );

    Task<CreatedCashMovement> AddCashMovementAsync(
        ClinicContext context,
        CreateCashMovement request,
        string? idempotencyKey,
        CancellationToken ct
    );

    Task<CashRegisterSummary> GetDailyCashRegisterAsync(
        Guid clinic,
        string? dateString,
        CancellationToken ct
    );

    Task<CashReconciliationReport> GetCashReconciliationAsync(
        Guid clinic,
        string? dateString,
        CancellationToken ct
    );

    Task<BlindCashCloseResult?> GetCashClosureAsync(Guid clinic, string date, CancellationToken ct);

    Task ReopenCashClosureAsync(
        ClinicContext context,
        string date,
        ReopenCashClosure request,
        CancellationToken ct
    );

    Task<BlindCashCloseResult> PerformBlindCashCloseAsync(
        ClinicContext context,
        BlindCashCloseRequest request,
        CancellationToken ct
    );
}

/// <summary>Segregated ISP contract for patient clinical records and evolution timeline.</summary>
public interface IClinicalRecordsApplicationService
{
    Task<ClinicalRecordView> AddClinicalRecordAsync(
        ClinicContext context,
        Guid patientId,
        CreateClinicalRecord request,
        CancellationToken ct,
        string? idempotencyKey = null
    );

    Task<ClinicalRecordView> UpdateClinicalRecordAsync(
        ClinicContext context,
        Guid patientId,
        Guid recordId,
        UpdateClinicalRecord request,
        CancellationToken ct
    );

    Task<IReadOnlyList<ClinicalRecordView>> GetPatientClinicalTimelineAsync(
        ClinicContext context,
        Guid patientId,
        CancellationToken ct
    );
}

/// <summary>Segregated ISP contract for clinic activity and daily financial summary reports.</summary>
public interface IReportsApplicationService
{
    Task<DailySummaryReport> GetDailySummaryAsync(Guid clinic, string? dateString, CancellationToken ct);
    Task<ActivityReport> GetActivityReportAsync(Guid clinic, string from, string to, CancellationToken ct);
}
