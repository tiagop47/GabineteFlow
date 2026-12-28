using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Invoicing;
using GabineteFlow.Scheduling.Abstractions;

namespace GabineteFlow.Infrastructure.Repositories;

/// <summary>
/// Compatibility facade composing the six segregated tenant-plane repositories.
/// New services should inject the focused repository interface they require (ISP).
/// </summary>
public sealed class ClinicRepository : IClinicRepository
{
    private readonly IWorkspaceCatalogRepository catalog;
    private readonly IPatientRepository patients;
    private readonly IAppointmentRepository appointments;
    private readonly ICashRegisterRepository cash;
    private readonly IClinicalRecordsRepository clinicalRecords;
    private readonly IReportsRepository reports;

    public ClinicRepository(
        IWorkspaceCatalogRepository catalog,
        IPatientRepository patients,
        IAppointmentRepository appointments,
        ICashRegisterRepository cash,
        IClinicalRecordsRepository clinicalRecords,
        IReportsRepository reports
    )
    {
        this.catalog = catalog;
        this.patients = patients;
        this.appointments = appointments;
        this.cash = cash;
        this.clinicalRecords = clinicalRecords;
        this.reports = reports;
    }

    public ClinicRepository(
        ApplicationDbContext db,
        TimeProvider clock,
        AgendaAccessContext? access = null,
        ICallerContextAccessor? caller = null,
        IEstablishmentDirectory? directory = null,
        IEstablishmentAccessService? entitlements = null,
        IFiscalPlanner? fiscalPlanner = null
    )
        : this(
            new WorkspaceCatalogRepository(db, clock, access, caller),
            new PatientRepository(db, clock, access, caller, directory, entitlements),
            new AppointmentRepository(db, clock, access, caller),
            new CashRegisterRepository(db, clock, caller, fiscalPlanner),
            new ClinicalRecordsRepository(db, clock, access, caller, directory, entitlements),
            new ReportsRepository(db, access, caller)
        ) { }

    // IWorkspaceCatalogRepository
    public Task<Guid> GetOrganizationIdAsync(Guid clinic, CancellationToken ct) =>
        catalog.GetOrganizationIdAsync(clinic, ct);

    public Task<WorkspaceView> GetWorkspaceAsync(Guid clinic, CancellationToken ct) =>
        catalog.GetWorkspaceAsync(clinic, ct);

    public Task<WorkspaceView> UpdateWorkspaceAsync(
        ClinicContext context,
        UpdateWorkspace request,
        CancellationToken ct
    ) => catalog.UpdateWorkspaceAsync(context, request, ct);

    public Task<PagedResult<ServiceView>> ServicesPageAsync(
        Guid clinic,
        string query,
        int page,
        int pageSize,
        bool? active,
        CancellationToken ct
    ) => catalog.ServicesPageAsync(clinic, query, page, pageSize, active, ct);

    public Task<IReadOnlyList<ServiceView>> ListServicesAsync(Guid clinic, CancellationToken ct) =>
        catalog.ListServicesAsync(clinic, ct);

    public Task AddServiceAsync(Service service, string actor, CancellationToken ct) =>
        catalog.AddServiceAsync(service, actor, ct);

    public Task<Service> UpdateServiceAsync(
        ClinicContext context,
        Guid id,
        UpdateService request,
        CancellationToken ct
    ) => catalog.UpdateServiceAsync(context, id, request, ct);

    public Task<Service> SetServiceActiveAsync(
        ClinicContext context,
        Guid id,
        ChangeActive request,
        CancellationToken ct
    ) => catalog.SetServiceActiveAsync(context, id, request, ct);

    public Task<PagedResult<PractitionerView>> PractitionersPageAsync(
        Guid clinic,
        string query,
        int page,
        int pageSize,
        CancellationToken ct
    ) => catalog.PractitionersPageAsync(clinic, query, page, pageSize, ct);

    public Task<IReadOnlyList<PractitionerView>> ListPractitionersAsync(Guid clinic, CancellationToken ct) =>
        catalog.ListPractitionersAsync(clinic, ct);

    public Task AddPractitionerAsync(Practitioner practitioner, string actor, CancellationToken ct) =>
        catalog.AddPractitionerAsync(practitioner, actor, ct);

    public Task<Practitioner> UpdatePractitionerAsync(
        ClinicContext context,
        Guid id,
        UpdatePractitioner request,
        CancellationToken ct
    ) => catalog.UpdatePractitionerAsync(context, id, request, ct);

    public Task<IReadOnlyList<CatalogTypeView>> ListCatalogTypesAsync(Guid clinic, CancellationToken ct) =>
        catalog.ListCatalogTypesAsync(clinic, ct);

    public Task AddCatalogTypeAsync(CatalogType type, string actor, CancellationToken ct) =>
        catalog.AddCatalogTypeAsync(type, actor, ct);

    public Task<CatalogType> UpdateCatalogTypeAsync(
        ClinicContext context,
        Guid id,
        UpdateCatalogType request,
        CancellationToken ct
    ) => catalog.UpdateCatalogTypeAsync(context, id, request, ct);

    public Task<CatalogType> SetCatalogTypeActiveAsync(
        ClinicContext context,
        Guid id,
        ChangeActive request,
        CancellationToken ct
    ) => catalog.SetCatalogTypeActiveAsync(context, id, request, ct);

    // IPatientRepository
    public Task<PagedResult<PatientView>> PatientsPageAsync(
        Guid clinic,
        string query,
        int page,
        int pageSize,
        CancellationToken ct,
        bool archived = false
    ) => patients.PatientsPageAsync(clinic, query, page, pageSize, ct, archived);

    public Task<IReadOnlyList<PatientView>> SearchPatientsAsync(
        Guid clinic,
        string query,
        int page,
        CancellationToken ct
    ) => patients.SearchPatientsAsync(clinic, query, page, ct);

    public Task AddPatientAsync(
        Patient patient,
        ExternalCustomerReference? reference,
        ClinicContext context,
        CancellationToken ct
    ) => patients.AddPatientAsync(patient, reference, context, ct);

    public Task<Patient> UpdatePatientAsync(
        ClinicContext context,
        Guid id,
        UpdatePatient request,
        CancellationToken ct
    ) => patients.UpdatePatientAsync(context, id, request, ct);

    public Task<Patient> SetPatientActiveAsync(
        ClinicContext context,
        Guid id,
        ChangeActive request,
        CancellationToken ct
    ) => patients.SetPatientActiveAsync(context, id, request, ct);

    public Task<ExternalCustomerReference?> GetReferenceAsync(
        Guid clinic,
        Guid patient,
        CancellationToken ct
    ) => patients.GetReferenceAsync(clinic, patient, ct);

    public Task<bool> HasXdReferenceAsync(Guid organizationId, Guid patientId, CancellationToken ct) =>
        patients.HasXdReferenceAsync(organizationId, patientId, ct);

    public Task<PagedResult<PatientAppointmentHistoryItem>> PatientAppointmentHistoryAsync(
        Guid clinic,
        Guid patient,
        int page,
        int pageSize,
        CancellationToken ct
    ) => patients.PatientAppointmentHistoryAsync(clinic, patient, page, pageSize, ct);

    public Task<IReadOnlyList<Guid>> AuthorizedHistoryClinicsAsync(
        Guid clinic,
        CancellationToken ct,
        bool clinical = false
    ) => patients.AuthorizedHistoryClinicsAsync(clinic, ct, clinical);

    // IAppointmentRepository
    public Task<Patient?> GetPatientAsync(Guid clinic, Guid id, CancellationToken ct) =>
        appointments.GetPatientAsync(clinic, id, ct);

    public Task<Service?> GetServiceAsync(Guid clinic, Guid id, CancellationToken ct) =>
        appointments.GetServiceAsync(clinic, id, ct);

    public Task<Practitioner?> GetPractitionerAsync(Guid clinic, Guid id, CancellationToken ct) =>
        appointments.GetPractitionerAsync(clinic, id, ct);

    public Task<CreatedAppointment?> ReplayAsync(
        ClinicContext context,
        string key,
        string hash,
        CancellationToken ct
    ) => appointments.ReplayAsync(context, key, hash, ct);

    public Task<CreatedAppointment> AddAppointmentAsync(
        ClinicContext context,
        Guid patientId,
        Guid serviceId,
        Guid practitionerId,
        string key,
        string hash,
        Func<Patient, Service, Practitioner, Appointment> build,
        CancellationToken ct
    ) =>
        appointments.AddAppointmentAsync(context, patientId, serviceId, practitionerId, key, hash, build, ct);

    public Task<AppointmentView> ApproveOnlineAppointmentAsync(
        ClinicContext context,
        Guid id,
        int version,
        Guid? existingPatientId,
        CancellationToken ct
    ) => appointments.ApproveOnlineAppointmentAsync(context, id, version, existingPatientId, ct);

    public Task<AppointmentView?> GetAppointmentAsync(Guid clinic, Guid id, CancellationToken ct) =>
        appointments.GetAppointmentAsync(clinic, id, ct);

    public Task<IReadOnlyList<AppointmentView>> ListAppointmentsAsync(
        Guid clinic,
        DateTimeOffset from,
        DateTimeOffset to,
        Guid? patient,
        CancellationToken ct
    ) => appointments.ListAppointmentsAsync(clinic, from, to, patient, ct);

    public Task<AppointmentView> UpdateAppointmentAsync(
        ClinicContext context,
        Guid id,
        int version,
        Action<Appointment> update,
        string action,
        CancellationToken ct
    ) => appointments.UpdateAppointmentAsync(context, id, version, update, action, ct);

    public Task<AppointmentView> RescheduleAppointmentAsync(
        ClinicContext context,
        Guid id,
        int version,
        DateTimeOffset startsAt,
        int durationMinutes,
        Guid? practitionerId,
        CancellationToken ct
    ) =>
        appointments.RescheduleAppointmentAsync(
            context,
            id,
            version,
            startsAt,
            durationMinutes,
            practitionerId,
            ct
        );

    // ICashRegisterRepository
    public Task<CashMovementView?> GetAppointmentPaymentAsync(
        Guid clinic,
        Guid appointment,
        CancellationToken ct
    ) => cash.GetAppointmentPaymentAsync(clinic, appointment, ct);

    public Task<CashClosure?> GetOpenCashClosureAsync(Guid clinic, DateOnly date, CancellationToken ct) =>
        cash.GetOpenCashClosureAsync(clinic, date, ct);

    public Task AddCashClosureAsync(
        CashClosure closure,
        string actor,
        string alreadyClosed,
        CancellationToken ct
    ) => cash.AddCashClosureAsync(closure, actor, alreadyClosed, ct);

    public Task<(CashClosure Closure, CashRegisterSummary Summary)> CloseCashDayAsync(
        ClinicContext context,
        BlindCashCloseRequest request,
        DateTimeOffset closedAt,
        string alreadyClosed,
        CancellationToken ct
    ) => cash.CloseCashDayAsync(context, request, closedAt, alreadyClosed, ct);

    public Task ReopenCashClosureAsync(
        ClinicContext context,
        DateOnly date,
        string reason,
        DateTimeOffset at,
        CancellationToken ct
    ) => cash.ReopenCashClosureAsync(context, date, reason, at, ct);

    public Task<CashMovementView> AddCashMovementAsync(
        ClinicContext context,
        CashMovement movement,
        CancellationToken ct
    ) => cash.AddCashMovementAsync(context, movement, ct);

    public Task<CreatedCashMovement> AddCashMovementWithIdempotencyAsync(
        ClinicContext context,
        CashMovement movement,
        CancellationToken ct
    ) => cash.AddCashMovementWithIdempotencyAsync(context, movement, ct);

    public Task<IReadOnlyList<CashMovementView>> ListCashMovementsAsync(
        Guid clinic,
        DateOnly date,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken ct
    ) => cash.ListCashMovementsAsync(clinic, date, from, to, ct);

    // IClinicalRecordsRepository
    public Task<ClinicalRecord?> GetClinicalRecordAsync(Guid clinic, Guid id, CancellationToken ct) =>
        clinicalRecords.GetClinicalRecordAsync(clinic, id, ct);

    public Task<IReadOnlyList<ClinicalRecordView>> ListClinicalRecordsByPatientAsync(
        Guid clinic,
        Guid patientId,
        bool includeConfidential,
        CancellationToken ct
    ) => clinicalRecords.ListClinicalRecordsByPatientAsync(clinic, patientId, includeConfidential, ct);

    public Task<ClinicalRecord> AddClinicalRecordAsync(
        ClinicalRecord record,
        string actor,
        CancellationToken ct
    ) => clinicalRecords.AddClinicalRecordAsync(record, actor, ct);

    public Task<ClinicalRecord> AddIdempotentClinicalRecordAsync(
        ClinicContext context,
        string keyHash,
        string requestHash,
        Func<Task<ClinicalRecord>> create,
        CancellationToken ct
    ) => clinicalRecords.AddIdempotentClinicalRecordAsync(context, keyHash, requestHash, create, ct);

    public Task<ClinicalRecord> UpdateClinicalRecordAsync(
        ClinicalRecord record,
        string actor,
        CancellationToken ct
    ) => clinicalRecords.UpdateClinicalRecordAsync(record, actor, ct);

    public Task<IReadOnlyList<PatientPreIntakeExport>> ListPatientPreIntakesAsync(
        Guid clinic,
        Guid patientId,
        CancellationToken ct
    ) => clinicalRecords.ListPatientPreIntakesAsync(clinic, patientId, ct);

    // IReportsRepository
    public Task<ActivityReport> GetActivityReportAsync(
        Guid clinic,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken ct
    ) => reports.GetActivityReportAsync(clinic, from, to, ct);

    public Task<DailySummarySnapshot> GetDailySummarySnapshotAsync(
        Guid clinic,
        DateOnly date,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken ct
    ) => reports.GetDailySummarySnapshotAsync(clinic, date, from, to, ct);
}
