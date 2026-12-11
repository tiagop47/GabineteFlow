using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Mappers;
using GabineteFlow.Domain;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Services;

namespace GabineteFlow.Application.Services;

public sealed class ClinicApplication : IClinicApplicationService
{
    private readonly IClinicRepository store;
    private readonly IXdIntegrationService xd;
    private readonly TimeProvider clock;
    private readonly IOrganizationModules? modules;
    private readonly AppointmentApplication appointments;
    private readonly CashRegisterApplicationService cashRegister;
    private readonly ClinicalRecordsApplicationService clinicalRecords;
    private readonly XdCustomerSyncApplicationService xdCustomerSync;
    private readonly ClinicCatalogApplicationService catalog;

    public ClinicApplication(
        IClinicRepository store,
        IXdIntegrationService xd,
        TimeProvider clock,
        IOrganizationModules? modules = null
    )
        : this(
            store,
            xd,
            clock,
            modules,
            new CashRegisterApplicationService(store, xd, clock),
            new ClinicalRecordsApplicationService(store, clock),
            new XdCustomerSyncApplicationService(store, xd, clock),
            new ClinicCatalogApplicationService(store)
        ) { }

    public ClinicApplication(
        IClinicRepository store,
        IXdIntegrationService xd,
        TimeProvider clock,
        IOrganizationModules? modules,
        CashRegisterApplicationService cashRegister,
        ClinicalRecordsApplicationService clinicalRecords,
        XdCustomerSyncApplicationService xdCustomerSync,
        ClinicCatalogApplicationService catalog
    )
    {
        this.store = store;
        this.xd = xd;
        this.clock = clock;
        this.modules = modules;
        this.appointments = new AppointmentApplication(store, clock);
        this.cashRegister = cashRegister;
        this.clinicalRecords = clinicalRecords;
        this.xdCustomerSync = xdCustomerSync;
        this.catalog = catalog;
    }

    public Task<AppointmentView> AuthorizeClinicalAccessAsync(
        ClinicContext context,
        Guid id,
        int version,
        CancellationToken ct
    ) => clinicalRecords.AuthorizeClinicalAccessAsync(context, id, version, ct);

    public Task<AppointmentView> RecordAttendanceAsync(
        ClinicContext context,
        Guid id,
        int version,
        string state,
        bool arrivalOnly,
        CancellationToken ct
    ) =>
        store.UpdateAppointmentAsync(
            context,
            id,
            version,
            appointment => appointment.RecordAttendance(arrivalOnly ? "Arrived" : state),
            arrivalOnly ? "Appointment.ArrivalRegistered" : "Appointment.AttendanceChanged",
            ct
        );

    public async Task<PatientView> UpdatePatientAsync(
        ClinicContext context,
        Guid id,
        UpdatePatient request,
        CancellationToken ct
    ) => (await store.UpdatePatientAsync(context, id, request, ct)).ToDto();

    public async Task<PatientView> SetPatientActiveAsync(
        ClinicContext context,
        Guid id,
        ChangeActive request,
        CancellationToken ct
    )
    {
        Rules.Identifier(id, "Cliente");
        if (request.Version < 1)
            throw new DomainException("Versão inválida.");
        return (await store.SetPatientActiveAsync(context, id, request, ct)).ToDto();
    }

    public Task<ServiceView> UpdateServiceAsync(
        ClinicContext context,
        Guid id,
        UpdateService request,
        CancellationToken ct
    ) => catalog.UpdateServiceAsync(context, id, request, ct);

    public Task<ServiceView> SetServiceActiveAsync(
        ClinicContext context,
        Guid id,
        ChangeActive request,
        CancellationToken ct
    ) => catalog.SetServiceActiveAsync(context, id, request, ct);

    public Task<CatalogTypeView> SetCatalogTypeActiveAsync(
        ClinicContext context,
        Guid id,
        ChangeActive request,
        CancellationToken ct
    ) => catalog.SetCatalogTypeActiveAsync(context, id, request, ct);

    public Task<PractitionerView> UpdatePractitionerAsync(
        ClinicContext context,
        Guid id,
        UpdatePractitioner request,
        CancellationToken ct
    ) => catalog.UpdatePractitionerAsync(context, id, request, ct);

    public Task<IReadOnlyList<CatalogTypeView>> ListCatalogTypesAsync(Guid clinic, CancellationToken ct) =>
        catalog.ListCatalogTypesAsync(clinic, ct);

    public Task<CatalogTypeView> CreateCatalogTypeAsync(
        ClinicContext context,
        CreateCatalogType request,
        CancellationToken ct
    ) => catalog.CreateCatalogTypeAsync(context, request, ct);

    public Task<CatalogTypeView> UpdateCatalogTypeAsync(
        ClinicContext context,
        Guid id,
        UpdateCatalogType request,
        CancellationToken ct
    ) => catalog.UpdateCatalogTypeAsync(context, id, request, ct);

    private static string PageQuery(string? query, int page, int pageSize)
    {
        if (query?.Length > 100 || page is < 1 or > 10000 || pageSize is < 1 or > 100)
            throw new DomainException("Pesquisa ou paginação inválida.");
        return query?.Trim() ?? "";
    }

    public async Task<PagedResult<PatientView>> PatientsPageAsync(
        Guid clinic,
        string? query,
        int page,
        int pageSize,
        CancellationToken ct,
        bool archived = false
    )
    {
        var cleanQuery = PageQuery(query, page, pageSize);
        return await store.PatientsPageAsync(clinic, cleanQuery, page, pageSize, ct, archived);
    }

    public async Task<PagedResult<ServiceView>> ServicesPageAsync(
        Guid clinic,
        string? query,
        int page,
        int pageSize,
        string? status,
        CancellationToken ct
    )
    {
        bool? active = status?.Trim().ToLowerInvariant() switch
        {
            null or "" or "all" => null,
            "active" => true,
            "inactive" => false,
            _ => throw new DomainException("Estado inválido: use active, inactive ou all."),
        };
        return await store.ServicesPageAsync(
            clinic,
            PageQuery(query, page, pageSize),
            page,
            pageSize,
            active,
            ct
        );
    }

    public async Task<PagedResult<PractitionerView>> PractitionersPageAsync(
        Guid clinic,
        string? query,
        int page,
        int pageSize,
        CancellationToken ct
    )
    {
        return await store.PractitionersPageAsync(
            clinic,
            PageQuery(query, page, pageSize),
            page,
            pageSize,
            ct
        );
    }

    public Task<WorkspaceView> UpdateWorkspaceAsync(
        ClinicContext context,
        UpdateWorkspace request,
        CancellationToken ct
    )
    {
        var clinic = new Clinic(context.ClinicId, request.Name, request.TimeZone);
        if (request.TicketWidthMm is int width)
            clinic.UpdateTicketWidth(width);
        return store.UpdateWorkspaceAsync(
            context,
            request with
            {
                Name = clinic.Name,
                TimeZone = clinic.TimeZone,
            },
            ct
        );
    }

    public async Task<PatientView> CreatePatientAsync(
        ClinicContext context,
        CreatePatient request,
        CancellationToken ct
    )
    {
        var patient = await NewPatient(context.ClinicId, request, ct);
        await store.AddPatientAsync(patient, null, context, ct);
        return patient.ToDto();
    }

    public async Task<PatientView> ImportPatientAsync(
        ClinicContext context,
        int customerId,
        CancellationToken ct
    )
    {
        var customer = await VerifiedCustomer(context.ClinicId, customerId, ct);
        var key = Rules.Text(customer.Key, 50, "Chave XD");
        await EnsureXdCustomerNotLinkedAsync(context.ClinicId, customer.Id, key, ct);
        var patient = await NewPatient(
            context.ClinicId,
            new(customer.Name, customer.Email, customer.Phone, customer.TaxNumber),
            ct
        );
        await store.AddPatientAsync(patient, Reference(context.ClinicId, patient.Id, customer), context, ct);
        return patient.ToDto();
    }

    public async Task LinkPatientAsync(
        ClinicContext context,
        Guid patientId,
        int customerId,
        CancellationToken ct
    )
    {
        Rules.Identifier(patientId, "Cliente");
        if (customerId <= 0)
            throw new DomainException("Identificador XD inválido.");
        var patient =
            await store.GetPatientAsync(context.ClinicId, patientId, ct) ?? throw new NotFoundException();
        if (!patient.Active)
            throw new DomainException("O cliente está inativo.");
        var customer = await VerifiedCustomer(context.ClinicId, customerId, ct);
        var key = Rules.Text(customer.Key, 50, "Chave XD");
        if (
            !string.IsNullOrEmpty(patient.TaxNumber)
            && !string.IsNullOrEmpty(customer.TaxNumber)
            && !string.Equals(
                patient.TaxNumber.Trim(),
                customer.TaxNumber.Trim(),
                StringComparison.OrdinalIgnoreCase
            )
        )
            throw new ConflictException(
                "O NIF do cliente difere do registo XD. Reveja a identificação antes de associar."
            );
        var current = await store.GetReferenceAsync(context.ClinicId, patientId, ct);
        if (current is not null)
        {
            if (
                current.ConnectionId == xd.ConnectionId
                && current.CustomerId == customer.Id
                && string.Equals(current.CustomerKey, key, StringComparison.OrdinalIgnoreCase)
            )
                return;
            throw new ConflictException("O cliente já tem uma ligação XD. A substituição exige revisão.");
        }
        await EnsureXdCustomerNotLinkedAsync(context.ClinicId, customer.Id, key, ct);
        await store.LinkCustomerAsync(Reference(context.ClinicId, patientId, customer), context.ActorId, ct);
    }

    private async Task EnsureXdCustomerNotLinkedAsync(
        Guid clinicId,
        int customerId,
        string customerKey,
        CancellationToken ct
    )
    {
        var linkedIds = await store.GetLinkedCustomerIdsAsync(clinicId, xd.ConnectionId, ct);
        if (linkedIds is not null && linkedIds.Contains(customerId))
            throw new ConflictException("Este cliente XD já está associado a uma ficha neste gabinete.");
        var linkedKeys = await store.GetLinkedCustomerKeysAsync(clinicId, xd.ConnectionId, ct);
        if (
            linkedKeys is not null
            && linkedKeys.Any(x => string.Equals(x, customerKey, StringComparison.OrdinalIgnoreCase))
        )
            throw new ConflictException(
                "Já existe uma ficha associada à mesma chave de cliente XD neste gabinete."
            );
    }

    private async Task<XdCustomer> VerifiedCustomer(Guid clinicId, int id, CancellationToken ct)
    {
        if (id <= 0)
            throw new DomainException("Identificador XD inválido.");
        var customer = await xd.GetCustomerAsync(id, ct) ?? throw new NotFoundException();
        if (customer.Inactive)
            throw new ConflictException("O cliente XD está inativo.");
        var erased = await store.GetErasedCustomerIdsAsync(clinicId, xd.ConnectionId, ct);
        if (erased.Contains(id))
            throw new ConflictException(
                "Os dados deste cliente XD foram anonimizados a pedido do titular e não podem ser importados."
            );
        return customer;
    }

    public Task<XdSyncResult> SyncAllXdCustomersAsync(
        ClinicContext context,
        CancellationToken ct,
        string? planToken = null
    ) => xdCustomerSync.SyncAllXdCustomersAsync(context, ct, planToken);

    public Task<XdSyncPreview> PreviewXdSyncAsync(ClinicContext context, CancellationToken ct) =>
        xdCustomerSync.PreviewXdSyncAsync(context, ct);

    public Task<PagedResult<PatientView>> PatientsNotInXdAsync(
        ClinicContext context,
        int page,
        int pageSize,
        CancellationToken ct
    ) => xdCustomerSync.PatientsNotInXdAsync(context, page, pageSize, ct);

    public Task<IReadOnlyList<XdContactIssueView>> XdContactIssuesAsync(Guid clinic, CancellationToken ct) =>
        xdCustomerSync.XdContactIssuesAsync(clinic, ct);

    public Task ResolveXdContactIssueAsync(
        ClinicContext context,
        Guid id,
        bool useXd,
        CancellationToken ct
    ) => xdCustomerSync.ResolveXdContactIssueAsync(context, id, useXd, ct);

    public Task ResolveXdContactIssueAsync(
        ClinicContext context,
        Guid id,
        bool useXd,
        int? version,
        CancellationToken ct
    ) => xdCustomerSync.ResolveXdContactIssueAsync(context, id, useXd, version, ct);

    private ExternalCustomerReference Reference(Guid clinic, Guid patient, XdCustomer customer) =>
        new(clinic, patient, xd.ConnectionId, customer.Id, customer.Key, clock.GetUtcNow());

    private async Task<Patient> NewPatient(Guid clinic, CreatePatient request, CancellationToken ct)
    {
        Rules.Text(request.Name, 100, "Nome");
        Rules.Email(request.Email);
        Rules.Optional(request.Phone, 30, "Telefone");
        Patient.NormalizeTaxNumber(request.TaxNumber);
        return request.ToEntity(await store.GetOrganizationIdAsync(clinic, ct), clock.GetUtcNow());
    }

    public Task<PagedResult<PatientAppointmentHistoryItem>> PatientAppointmentHistoryAsync(
        Guid clinic,
        Guid patient,
        int page,
        int pageSize,
        CancellationToken ct
    )
    {
        PageQuery(null, page, pageSize);
        return store.PatientAppointmentHistoryAsync(clinic, patient, page, pageSize, ct);
    }

    public static DateTimeOffset ParseInstant(string? value) => AppointmentApplication.ParseInstant(value);

    public Task<CreatedAppointment> ScheduleAsync(
        ClinicContext context,
        ScheduleAppointment request,
        string key,
        CancellationToken ct
    ) => appointments.ScheduleAsync(context, request, key, ct);

    public async Task<AppointmentDetails> GetAppointmentAsync(
        Guid clinic,
        Guid id,
        bool enrich,
        CancellationToken ct
    )
    {
        var appointment = await store.GetAppointmentAsync(clinic, id, ct) ?? throw new NotFoundException();
        var patient =
            await store.GetPatientAsync(clinic, appointment.PatientId, ct) ?? throw new NotFoundException();
        var reference = patient.IsAnonymized
            ? null
            : await store.GetReferenceAsync(clinic, appointment.PatientId, ct);
        var info = new XdEnrichment(
            reference is null ? "NotLinked" : "NotRequested",
            null,
            reference?.VerifiedAt
        );
        if (enrich && reference is not null)
        {
            if (reference.ConnectionId != xd.ConnectionId)
                info = info with { Status = "ConnectionMismatch" };
            else
                try
                {
                    var customer = await xd.GetCustomerAsync(reference.CustomerId, ct);
                    info = info with
                    {
                        Status =
                            customer is null ? "Missing"
                            : customer.Key != reference.CustomerKey ? "IdentityMismatch"
                            : customer.Inactive ? "Inactive"
                            : "Available",
                        Customer = customer?.Key == reference.CustomerKey ? customer : null,
                    };
                }
                catch (XdUnavailableException)
                {
                    info = info with { Status = "Unavailable" };
                }
                catch (XdNotConfiguredException)
                {
                    info = info with { Status = "NotConfigured" };
                }
        }

        var payment = await store.GetAppointmentPaymentAsync(clinic, id, ct);
        return new(appointment, info, new(patient.Phone, patient.Email), payment);
    }

    public Task<AppointmentView> SettleFreeAppointmentAsync(
        ClinicContext context,
        Guid id,
        int version,
        CancellationToken ct
    ) => appointments.SettleFreeAsync(context, id, version, ct);

    public Task<AppointmentView> TransitionAsync(
        ClinicContext context,
        Guid id,
        int version,
        AppointmentStatus target,
        CancellationToken ct
    ) => appointments.TransitionAsync(context, id, version, target, ct);

    public Task<AppointmentView> RescheduleAsync(
        ClinicContext context,
        Guid id,
        int version,
        RescheduleAppointment request,
        CancellationToken ct
    ) => appointments.RescheduleAsync(context, id, version, request, ct);

    public Task<WorkspaceView> GetWorkspaceAsync(Guid clinic, CancellationToken ct) =>
        store.GetWorkspaceAsync(clinic, ct);

    public async Task<PatientView> GetPatientAsync(Guid clinic, Guid id, CancellationToken ct)
    {
        var patient = await store.GetPatientAsync(clinic, id, ct) ?? throw new NotFoundException();
        var view = patient.ToDto();
        if (patient.IsAnonymized)
            return view;
        if (!await store.HasXdReferenceAsync(patient.OrganizationId, id, ct))
            return view;
        view = view with { BirthDate = null, BirthDateReadOnly = true, LocalBirthDate = patient.BirthDate };
        if (modules is null || !await modules.HasModuleAsync(patient.OrganizationId, "XdSync", ct))
            return view;
        var reference = await store.GetReferenceAsync(clinic, id, ct);
        if (reference is null || !xd.Capabilities.CustomerRead || reference.ConnectionId != xd.ConnectionId)
            return view;
        try
        {
            var dates = await xd.GetCustomerBirthdaysAsync([reference.CustomerKey], ct);
            return view with
            {
                BirthDate = dates
                    .FirstOrDefault(x =>
                        string.Equals(
                            x.CustomerKey,
                            reference.CustomerKey,
                            StringComparison.OrdinalIgnoreCase
                        )
                    )
                    ?.BirthDate,
            };
        }
        catch (Exception ex) when (ex is XdUnavailableException or XdNotConfiguredException)
        {
            return view;
        }
    }

    public async Task<IReadOnlyList<PatientView>> SearchPatientsAsync(
        Guid clinic,
        string? query,
        int? page,
        CancellationToken ct
    )
    {
        if (page is < 1 or > 10000 || query?.Length > 100)
            throw new DomainException("Pesquisa ou página inválida.");

        var cleanQuery = query?.Trim() ?? "";
        return await store.SearchPatientsAsync(clinic, cleanQuery, page ?? 1, ct);
    }

    public Task<ServiceView> CreateServiceAsync(
        ClinicContext context,
        CreateService request,
        CancellationToken ct
    ) => catalog.CreateServiceAsync(context, request, ct);

    public Task<PractitionerView> CreatePractitionerAsync(
        ClinicContext context,
        CreatePractitioner request,
        CancellationToken ct
    ) => catalog.CreatePractitionerAsync(context, request, ct);

    public Task<IReadOnlyList<ServiceView>> ListServicesAsync(Guid clinic, CancellationToken ct) =>
        catalog.ListServicesAsync(clinic, ct);

    public Task<IReadOnlyList<PractitionerView>> ListPractitionersAsync(Guid clinic, CancellationToken ct) =>
        catalog.ListPractitionersAsync(clinic, ct);

    public Task<IReadOnlyList<AppointmentView>> ListAppointmentsAsync(
        Guid clinic,
        string from,
        string to,
        Guid? patient,
        CancellationToken ct
    ) => appointments.ListAppointmentsAsync(clinic, from, to, patient, ct);

    public XdCapabilities GetXdCapabilities() => xd.Capabilities;

    public Task<IReadOnlyList<XdCustomer>> SearchXdCustomersAsync(
        string query,
        int? afterId,
        CancellationToken ct
    ) => xdCustomerSync.SearchXdCustomersAsync(query, afterId, ct);

    public Task<IReadOnlyList<XdEmployee>> GetXdEmployeesAsync(CancellationToken ct) =>
        xdCustomerSync.GetXdEmployeesAsync(ct);

    public Task<CashMovementView> AddCashMovementAsync(
        ClinicContext context,
        CreateCashMovement request,
        CancellationToken ct
    ) => cashRegister.AddCashMovementAsync(context, request, ct);

    public Task<CreatedCashMovement> AddCashMovementAsync(
        ClinicContext context,
        CreateCashMovement request,
        string? idempotencyKey,
        CancellationToken ct
    ) => cashRegister.AddCashMovementAsync(context, request, idempotencyKey, ct);

    public Task<CashRegisterSummary> GetDailyCashRegisterAsync(
        Guid clinic,
        string? dateString,
        CancellationToken ct
    ) => cashRegister.GetDailyCashRegisterAsync(clinic, dateString, ct);

    public Task<DailySummaryReport> GetDailySummaryAsync(
        Guid clinic,
        string? dateString,
        CancellationToken ct
    ) => cashRegister.GetDailySummaryAsync(clinic, dateString, ct);

    public Task<CashReconciliationReport> GetCashReconciliationAsync(
        Guid clinic,
        string? dateString,
        CancellationToken ct
    ) => cashRegister.GetCashReconciliationAsync(clinic, dateString, ct);

    public Task<BlindCashCloseResult> PerformBlindCashCloseAsync(
        ClinicContext context,
        BlindCashCloseRequest request,
        CancellationToken ct
    ) => cashRegister.PerformBlindCashCloseAsync(context, request, ct);

    public Task<BlindCashCloseResult?> GetCashClosureAsync(Guid clinic, string date, CancellationToken ct) =>
        cashRegister.GetCashClosureAsync(clinic, date, ct);

    public Task ReopenCashClosureAsync(
        ClinicContext context,
        string date,
        ReopenCashClosure request,
        CancellationToken ct
    ) => cashRegister.ReopenCashClosureAsync(context, date, request, ct);

    public Task<ActivityReport> GetActivityReportAsync(
        Guid clinic,
        string from,
        string to,
        CancellationToken ct
    ) => cashRegister.GetActivityReportAsync(clinic, from, to, ct);

    public Task<ClinicalRecordView> AddClinicalRecordAsync(
        ClinicContext context,
        Guid patientId,
        CreateClinicalRecord request,
        CancellationToken ct,
        string? idempotencyKey = null
    ) => clinicalRecords.AddClinicalRecordAsync(context, patientId, request, ct, idempotencyKey);

    public Task<ClinicalRecordView> UpdateClinicalRecordAsync(
        ClinicContext context,
        Guid patientId,
        Guid recordId,
        UpdateClinicalRecord request,
        CancellationToken ct
    ) => clinicalRecords.UpdateClinicalRecordAsync(context, patientId, recordId, request, ct);

    public Task<IReadOnlyList<ClinicalRecordView>> GetPatientClinicalTimelineAsync(
        ClinicContext context,
        Guid patientId,
        CancellationToken ct
    ) => clinicalRecords.GetPatientClinicalTimelineAsync(context, patientId, ct);

    public Task<IReadOnlyList<PatientPreIntakeExport>> ListPatientPreIntakesAsync(
        Guid clinic,
        Guid patientId,
        CancellationToken ct
    ) => clinicalRecords.ListPatientPreIntakesAsync(clinic, patientId, ct);

    public Task<IReadOnlyList<Guid>> AuthorizedHistoryClinicsAsync(
        Guid clinic,
        CancellationToken ct,
        bool clinical = false
    ) => clinicalRecords.AuthorizedHistoryClinicsAsync(clinic, ct, clinical);
}
