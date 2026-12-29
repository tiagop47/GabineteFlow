using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Mappers;
using GabineteFlow.Domain;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Abstractions;
using GabineteFlow.Scheduling.Services;

namespace GabineteFlow.Application.Services;

public sealed partial class ClinicApplication : IClinicApplicationService
{
    private readonly IAppointmentRepository appointmentStore;
    private readonly IAppointmentApplication appointments;
    private readonly ICashRegisterRepository cash;
    private readonly CashRegisterApplicationService cashRegister;
    private readonly ClinicCatalogApplicationService catalog;
    private readonly ClinicalRecordsApplicationService clinicalRecords;
    private readonly TimeProvider clock;
    private readonly IOrganizationModules? modules;
    private readonly IPatientRepository patients;
    private readonly IWorkspaceCatalogRepository workspace;
    private readonly IXdIntegrationService xd;
    private readonly XdCustomerSyncApplicationService xdCustomerSync;
    private readonly IXdCustomerLinkRepository xdLinks;

    public ClinicApplication(
        IClinicRepository store,
        IXdCustomerLinkRepository xdLinks,
        IXdIntegrationService xd,
        TimeProvider clock,
        IOrganizationModules? modules = null
    )
        : this(
            store,
            store,
            store,
            store,
            xdLinks,
            xd,
            clock,
            modules,
            new AppointmentApplication(store, clock),
            new CashRegisterApplicationService(store, xd, clock),
            new ClinicalRecordsApplicationService(store, clock),
            new XdCustomerSyncApplicationService(store, xdLinks, xd, clock),
            new ClinicCatalogApplicationService(store)
        ) { }

    public ClinicApplication(
        IWorkspaceCatalogRepository workspace,
        IPatientRepository patients,
        IAppointmentRepository appointmentStore,
        ICashRegisterRepository cash,
        IXdCustomerLinkRepository xdLinks,
        IXdIntegrationService xd,
        TimeProvider clock,
        IOrganizationModules? modules,
        IAppointmentApplication appointments,
        CashRegisterApplicationService cashRegister,
        ClinicalRecordsApplicationService clinicalRecords,
        XdCustomerSyncApplicationService xdCustomerSync,
        ClinicCatalogApplicationService catalog
    )
    {
        this.workspace = workspace;
        this.patients = patients;
        this.appointmentStore = appointmentStore;
        this.cash = cash;
        this.xdLinks = xdLinks;
        this.xd = xd;
        this.clock = clock;
        this.modules = modules;
        this.appointments = appointments;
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
    )
    {
        return clinicalRecords.AuthorizeClinicalAccessAsync(context, id, version, ct);
    }

    public Task<AppointmentView> RecordAttendanceAsync(
        ClinicContext context,
        Guid id,
        int version,
        string state,
        bool arrivalOnly,
        CancellationToken ct
    )
    {
        return appointmentStore.UpdateAppointmentAsync(
            context,
            id,
            version,
            appointment => appointment.RecordAttendance(arrivalOnly ? "Arrived" : state),
            arrivalOnly ? "Appointment.ArrivalRegistered" : "Appointment.AttendanceChanged",
            ct
        );
    }

    public async Task<PatientView> UpdatePatientAsync(
        ClinicContext context,
        Guid id,
        UpdatePatient request,
        CancellationToken ct
    )
    {
        return (await patients.UpdatePatientAsync(context, id, request, ct)).ToDto();
    }

    public async Task<PatientView> SetPatientActiveAsync(
        ClinicContext context,
        Guid id,
        ChangeActive request,
        CancellationToken ct
    )
    {
        Rules.Identifier(id, "Cliente");
        if (request.Version < 1)
        {
            throw new DomainException("Versão inválida.");
        }

        return (await patients.SetPatientActiveAsync(context, id, request, ct)).ToDto();
    }

    public Task<ServiceView> UpdateServiceAsync(
        ClinicContext context,
        Guid id,
        UpdateService request,
        CancellationToken ct
    )
    {
        return catalog.UpdateServiceAsync(context, id, request, ct);
    }

    public Task<ServiceView> SetServiceActiveAsync(
        ClinicContext context,
        Guid id,
        ChangeActive request,
        CancellationToken ct
    )
    {
        return catalog.SetServiceActiveAsync(context, id, request, ct);
    }

    public Task<CatalogTypeView> SetCatalogTypeActiveAsync(
        ClinicContext context,
        Guid id,
        ChangeActive request,
        CancellationToken ct
    )
    {
        return catalog.SetCatalogTypeActiveAsync(context, id, request, ct);
    }

    public Task<PractitionerView> UpdatePractitionerAsync(
        ClinicContext context,
        Guid id,
        UpdatePractitioner request,
        CancellationToken ct
    )
    {
        return catalog.UpdatePractitionerAsync(context, id, request, ct);
    }

    public Task<IReadOnlyList<CatalogTypeView>> ListCatalogTypesAsync(Guid clinic, CancellationToken ct)
    {
        return catalog.ListCatalogTypesAsync(clinic, ct);
    }

    public Task<CatalogTypeView> CreateCatalogTypeAsync(
        ClinicContext context,
        CreateCatalogType request,
        CancellationToken ct
    )
    {
        return catalog.CreateCatalogTypeAsync(context, request, ct);
    }

    public Task<CatalogTypeView> UpdateCatalogTypeAsync(
        ClinicContext context,
        Guid id,
        UpdateCatalogType request,
        CancellationToken ct
    )
    {
        return catalog.UpdateCatalogTypeAsync(context, id, request, ct);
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
        return await patients.PatientsPageAsync(clinic, cleanQuery, page, pageSize, ct, archived);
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
        return await workspace.ServicesPageAsync(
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
        return await workspace.PractitionersPageAsync(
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
        {
            clinic.UpdateTicketWidth(width);
        }

        return workspace.UpdateWorkspaceAsync(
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
        await patients.AddPatientAsync(patient, null, context, ct);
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
            new CreatePatient(customer.Name, customer.Email, customer.Phone, customer.TaxNumber),
            ct
        );
        await patients.AddPatientAsync(
            patient,
            Reference(context.ClinicId, patient.Id, customer),
            context,
            ct
        );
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
        {
            throw new DomainException("Identificador XD inválido.");
        }

        var patient =
            await appointmentStore.GetPatientAsync(context.ClinicId, patientId, ct)
            ?? throw new NotFoundException();
        if (!patient.Active)
        {
            throw new DomainException("O cliente está inativo.");
        }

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
        {
            throw new ConflictException(
                "O NIF do cliente difere do registo XD. Reveja a identificação antes de associar."
            );
        }

        var current = await patients.GetReferenceAsync(context.ClinicId, patientId, ct);
        if (current is not null)
        {
            if (
                current.ConnectionId == xd.ConnectionId
                && current.CustomerId == customer.Id
                && string.Equals(current.CustomerKey, key, StringComparison.OrdinalIgnoreCase)
            )
            {
                return;
            }

            throw new ConflictException("O cliente já tem uma ligação XD. A substituição exige revisão.");
        }

        await EnsureXdCustomerNotLinkedAsync(context.ClinicId, customer.Id, key, ct);
        await xdLinks.LinkCustomerAsync(
            Reference(context.ClinicId, patientId, customer),
            context.ActorId,
            ct
        );
    }

    public Task<XdSyncResult> SyncAllXdCustomersAsync(
        ClinicContext context,
        CancellationToken ct,
        string? planToken = null
    )
    {
        return xdCustomerSync.SyncAllXdCustomersAsync(context, ct, planToken);
    }

    public Task<XdSyncPreview> PreviewXdSyncAsync(ClinicContext context, CancellationToken ct)
    {
        return xdCustomerSync.PreviewXdSyncAsync(context, ct);
    }

    public Task<PagedResult<PatientView>> PatientsNotInXdAsync(
        ClinicContext context,
        int page,
        int pageSize,
        CancellationToken ct
    )
    {
        return xdCustomerSync.PatientsNotInXdAsync(context, page, pageSize, ct);
    }

    public Task<IReadOnlyList<XdContactIssueView>> XdContactIssuesAsync(Guid clinic, CancellationToken ct)
    {
        return xdCustomerSync.XdContactIssuesAsync(clinic, ct);
    }

    public Task ResolveXdContactIssueAsync(ClinicContext context, Guid id, bool useXd, CancellationToken ct)
    {
        return xdCustomerSync.ResolveXdContactIssueAsync(context, id, useXd, ct);
    }

    public Task ResolveXdContactIssueAsync(
        ClinicContext context,
        Guid id,
        bool useXd,
        int? version,
        CancellationToken ct
    )
    {
        return xdCustomerSync.ResolveXdContactIssueAsync(context, id, useXd, version, ct);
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
        return patients.PatientAppointmentHistoryAsync(clinic, patient, page, pageSize, ct);
    }

    public Task<AppointmentSeriesPreviewResponse> PreviewSeriesAsync(
        ClinicContext context,
        PreviewAppointmentSeriesRequest request,
        CancellationToken ct
    ) => appointments.PreviewSeriesAsync(context, request, ct);

    public Task<CreatedAppointmentSeries> ScheduleSeriesAsync(
        ClinicContext context,
        ScheduleAppointmentSeriesRequest request,
        string key,
        CancellationToken ct
    ) => appointments.ScheduleSeriesAsync(context, request, key, ct);

    public Task<CreatedAppointment> ScheduleAsync(
        ClinicContext context,
        ScheduleAppointment request,
        string key,
        CancellationToken ct
    )
    {
        return appointments.ScheduleAsync(context, request, key, ct);
    }

    public async Task<AppointmentDetails> GetAppointmentAsync(
        Guid clinic,
        Guid id,
        bool enrich,
        CancellationToken ct
    )
    {
        var appointment =
            await appointmentStore.GetAppointmentAsync(clinic, id, ct) ?? throw new NotFoundException();
        var patient =
            await appointmentStore.GetPatientAsync(clinic, appointment.PatientId, ct)
            ?? throw new NotFoundException();
        var reference = patient.IsAnonymized
            ? null
            : await patients.GetReferenceAsync(clinic, appointment.PatientId, ct);
        var info = new XdEnrichment(
            reference is null ? "NotLinked" : "NotRequested",
            null,
            reference?.VerifiedAt
        );
        if (enrich && reference is not null)
        {
            if (reference.ConnectionId != xd.ConnectionId)
            {
                info = info with { Status = "ConnectionMismatch" };
            }
            else
            {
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
        }

        var payment = await cash.GetAppointmentPaymentAsync(clinic, id, ct);
        return new AppointmentDetails(
            appointment,
            info,
            new AppointmentContact(patient.Phone, patient.Email),
            payment
        );
    }

    public Task<AppointmentView> SettleFreeAppointmentAsync(
        ClinicContext context,
        Guid id,
        int version,
        CancellationToken ct
    )
    {
        return appointments.SettleFreeAsync(context, id, version, ct);
    }

    public Task<AppointmentView> TransitionAsync(
        ClinicContext context,
        Guid id,
        int version,
        AppointmentStatus target,
        CancellationToken ct
    )
    {
        return appointments.TransitionAsync(context, id, version, target, ct);
    }

    public Task<AppointmentView> RescheduleAsync(
        ClinicContext context,
        Guid id,
        int version,
        RescheduleAppointment request,
        CancellationToken ct
    )
    {
        return appointments.RescheduleAsync(context, id, version, request, ct);
    }

    public Task<WorkspaceView> GetWorkspaceAsync(Guid clinic, CancellationToken ct)
    {
        return workspace.GetWorkspaceAsync(clinic, ct);
    }

    public async Task<IReadOnlyList<PatientView>> SearchPatientsAsync(
        Guid clinic,
        string? query,
        int? page,
        CancellationToken ct
    )
    {
        if (page is < 1 or > 10000 || query?.Length > 100)
        {
            throw new DomainException("Pesquisa ou página inválida.");
        }

        var cleanQuery = query?.Trim() ?? "";
        return await patients.SearchPatientsAsync(clinic, cleanQuery, page ?? 1, ct);
    }

    public Task<ServiceView> CreateServiceAsync(
        ClinicContext context,
        CreateService request,
        CancellationToken ct
    )
    {
        return catalog.CreateServiceAsync(context, request, ct);
    }

    public Task<PractitionerView> CreatePractitionerAsync(
        ClinicContext context,
        CreatePractitioner request,
        CancellationToken ct
    )
    {
        return catalog.CreatePractitionerAsync(context, request, ct);
    }

    public Task<IReadOnlyList<ServiceView>> ListServicesAsync(Guid clinic, CancellationToken ct)
    {
        return catalog.ListServicesAsync(clinic, ct);
    }

    public Task<IReadOnlyList<PractitionerView>> ListPractitionersAsync(Guid clinic, CancellationToken ct)
    {
        return catalog.ListPractitionersAsync(clinic, ct);
    }

    public Task<IReadOnlyList<AppointmentView>> ListAppointmentsAsync(
        Guid clinic,
        string from,
        string to,
        Guid? patient,
        CancellationToken ct
    )
    {
        return appointments.ListAppointmentsAsync(clinic, from, to, patient, ct);
    }

    public XdCapabilities GetXdCapabilities()
    {
        return xd.Capabilities;
    }

    public Task<IReadOnlyList<XdCustomer>> SearchXdCustomersAsync(
        string query,
        int? afterId,
        CancellationToken ct
    )
    {
        return xdCustomerSync.SearchXdCustomersAsync(query, afterId, ct);
    }

    public Task<IReadOnlyList<XdEmployee>> GetXdEmployeesAsync(CancellationToken ct)
    {
        return xdCustomerSync.GetXdEmployeesAsync(ct);
    }

    public Task<CashMovementView> AddCashMovementAsync(
        ClinicContext context,
        CreateCashMovement request,
        CancellationToken ct
    )
    {
        return cashRegister.AddCashMovementAsync(context, request, ct);
    }

    public Task<CreatedCashMovement> AddCashMovementAsync(
        ClinicContext context,
        CreateCashMovement request,
        string? idempotencyKey,
        CancellationToken ct
    )
    {
        return cashRegister.AddCashMovementAsync(context, request, idempotencyKey, ct);
    }

    public Task<CashRegisterSummary> GetDailyCashRegisterAsync(
        Guid clinic,
        string? dateString,
        CancellationToken ct
    )
    {
        return cashRegister.GetDailyCashRegisterAsync(clinic, dateString, ct);
    }

    public Task<DailySummaryReport> GetDailySummaryAsync(
        Guid clinic,
        string? dateString,
        CancellationToken ct
    )
    {
        return cashRegister.GetDailySummaryAsync(clinic, dateString, ct);
    }

    public Task<CashReconciliationReport> GetCashReconciliationAsync(
        Guid clinic,
        string? dateString,
        CancellationToken ct
    )
    {
        return cashRegister.GetCashReconciliationAsync(clinic, dateString, ct);
    }

    public Task<BlindCashCloseResult> PerformBlindCashCloseAsync(
        ClinicContext context,
        BlindCashCloseRequest request,
        CancellationToken ct
    )
    {
        return cashRegister.PerformBlindCashCloseAsync(context, request, ct);
    }

    public Task<BlindCashCloseResult?> GetCashClosureAsync(Guid clinic, string date, CancellationToken ct)
    {
        return cashRegister.GetCashClosureAsync(clinic, date, ct);
    }

    public Task ReopenCashClosureAsync(
        ClinicContext context,
        string date,
        ReopenCashClosure request,
        CancellationToken ct
    )
    {
        return cashRegister.ReopenCashClosureAsync(context, date, request, ct);
    }

    public Task<ActivityReport> GetActivityReportAsync(
        Guid clinic,
        string from,
        string to,
        CancellationToken ct
    )
    {
        return cashRegister.GetActivityReportAsync(clinic, from, to, ct);
    }

    public Task<ClinicalRecordView> AddClinicalRecordAsync(
        ClinicContext context,
        Guid patientId,
        CreateClinicalRecord request,
        CancellationToken ct,
        string? idempotencyKey = null
    )
    {
        return clinicalRecords.AddClinicalRecordAsync(context, patientId, request, ct, idempotencyKey);
    }

    public Task<ClinicalRecordView> UpdateClinicalRecordAsync(
        ClinicContext context,
        Guid patientId,
        Guid recordId,
        UpdateClinicalRecord request,
        CancellationToken ct
    )
    {
        return clinicalRecords.UpdateClinicalRecordAsync(context, patientId, recordId, request, ct);
    }

    public Task<IReadOnlyList<ClinicalRecordView>> GetPatientClinicalTimelineAsync(
        ClinicContext context,
        Guid patientId,
        CancellationToken ct
    )
    {
        return clinicalRecords.GetPatientClinicalTimelineAsync(context, patientId, ct);
    }

    public Task<IReadOnlyList<PatientPreIntakeExport>> ListPatientPreIntakesAsync(
        Guid clinic,
        Guid patientId,
        CancellationToken ct
    )
    {
        return clinicalRecords.ListPatientPreIntakesAsync(clinic, patientId, ct);
    }

    public Task<IReadOnlyList<Guid>> AuthorizedHistoryClinicsAsync(
        Guid clinic,
        CancellationToken ct,
        bool clinical = false
    )
    {
        return clinicalRecords.AuthorizedHistoryClinicsAsync(clinic, ct, clinical);
    }

    private static string PageQuery(string? query, int page, int pageSize)
    {
        if (query?.Length > 100 || page is < 1 or > 10000 || pageSize is < 1 or > 100)
        {
            throw new DomainException("Pesquisa ou paginação inválida.");
        }

        return query?.Trim() ?? "";
    }

    private async Task EnsureXdCustomerNotLinkedAsync(
        Guid clinicId,
        int customerId,
        string customerKey,
        CancellationToken ct
    )
    {
        var linkedIds = await xdLinks.GetLinkedCustomerIdsAsync(clinicId, xd.ConnectionId, ct);
        if (linkedIds is not null && linkedIds.Contains(customerId))
        {
            throw new ConflictException("Este cliente XD já está associado a uma ficha neste gabinete.");
        }

        var linkedKeys = await xdLinks.GetLinkedCustomerKeysAsync(clinicId, xd.ConnectionId, ct);
        if (
            linkedKeys is not null
            && linkedKeys.Any(x => string.Equals(x, customerKey, StringComparison.OrdinalIgnoreCase))
        )
        {
            throw new ConflictException(
                "Já existe uma ficha associada à mesma chave de cliente XD neste gabinete."
            );
        }
    }

    private async Task<XdCustomer> VerifiedCustomer(Guid clinicId, int id, CancellationToken ct)
    {
        if (id <= 0)
        {
            throw new DomainException("Identificador XD inválido.");
        }

        var customer = await xd.GetCustomerAsync(id, ct) ?? throw new NotFoundException();
        if (customer.Inactive)
        {
            throw new ConflictException("O cliente XD está inativo.");
        }

        var erased = await xdLinks.GetErasedCustomerIdsAsync(clinicId, xd.ConnectionId, ct);
        if (erased.Contains(id))
        {
            throw new ConflictException(
                "Os dados deste cliente XD foram anonimizados a pedido do titular e não podem ser importados."
            );
        }

        return customer;
    }

    private ExternalCustomerReference Reference(Guid clinic, Guid patient, XdCustomer customer)
    {
        return new ExternalCustomerReference(
            clinic,
            patient,
            xd.ConnectionId,
            customer.Id,
            customer.Key,
            clock.GetUtcNow()
        );
    }

    private async Task<Patient> NewPatient(Guid clinic, CreatePatient request, CancellationToken ct)
    {
        Rules.Text(request.Name, 100, "Nome");
        Rules.Email(request.Email);
        Rules.Optional(request.Phone, 30, "Telefone");
        Patient.NormalizeTaxNumber(request.TaxNumber);
        var organization = await workspace.GetOrganizationIdAsync(clinic, ct);
        DateOnly? localToday = null;
        if (request.BirthDate.HasValue)
        {
            var ws = await workspace.GetWorkspaceAsync(clinic, ct);
            var zone = TimeZoneInfo.FindSystemTimeZoneById(ws.TimeZone);
            var now = clock.GetUtcNow();
            localToday = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
            return request.ToEntity(organization, now, localToday);
        }

        return request.ToEntity(organization, clock.GetUtcNow());
    }

    public static DateTimeOffset ParseInstant(string? value)
    {
        return AppointmentApplication.ParseInstant(value);
    }
}
