using System.Globalization;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Mappers;
using GabineteFlow.Domain;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Services;

namespace GabineteFlow.Application.Services;

public sealed class ClinicApplication(
    IClinicRepository store,
    IXdIntegrationService xd,
    TimeProvider clock,
    IOrganizationModules? modules = null
) : IClinicApplicationService
{
    private readonly AppointmentApplication appointments = new(store, clock);

    public Task<AppointmentView> AuthorizeClinicalAccessAsync(
        ClinicContext context,
        Guid id,
        int version,
        CancellationToken ct
    ) =>
        store.UpdateAppointmentAsync(
            context,
            id,
            version,
            appointment => appointment.AuthorizeClinicalAccess(),
            "Appointment.ClinicalAccessAuthorized",
            ct
        );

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

    public async Task<ServiceView> UpdateServiceAsync(
        ClinicContext context,
        Guid id,
        UpdateService request,
        CancellationToken ct
    ) => (await store.UpdateServiceAsync(context, id, request, ct)).ToDto();

    public async Task<ServiceView> SetServiceActiveAsync(
        ClinicContext context,
        Guid id,
        ChangeActive request,
        CancellationToken ct
    ) => (await store.SetServiceActiveAsync(context, id, request, ct)).ToDto();

    public async Task<CatalogTypeView> SetCatalogTypeActiveAsync(
        ClinicContext context,
        Guid id,
        ChangeActive request,
        CancellationToken ct
    ) => ToView(await store.SetCatalogTypeActiveAsync(context, id, request, ct));

    private static CatalogTypeView ToView(CatalogType type) =>
        new(type.Id, type.Kind, type.Name, type.Version, type.Active, type.Description);

    public async Task<PractitionerView> UpdatePractitionerAsync(
        ClinicContext context,
        Guid id,
        UpdatePractitioner request,
        CancellationToken ct
    ) => (await store.UpdatePractitionerAsync(context, id, request, ct)).ToDto();

    public async Task<IReadOnlyList<CatalogTypeView>> ListCatalogTypesAsync(
        Guid clinic,
        CancellationToken ct
    ) => await store.ListCatalogTypesAsync(clinic, ct);

    public async Task<CatalogTypeView> CreateCatalogTypeAsync(
        ClinicContext context,
        CreateCatalogType request,
        CancellationToken ct
    )
    {
        var type = new CatalogType(context.ClinicId, request.Kind, request.Name, request.Description);
        await store.AddCatalogTypeAsync(type, context.ActorId, ct);
        return ToView(type);
    }

    public async Task<CatalogTypeView> UpdateCatalogTypeAsync(
        ClinicContext context,
        Guid id,
        UpdateCatalogType request,
        CancellationToken ct
    )
    {
        var type = await store.UpdateCatalogTypeAsync(context, id, request, ct);
        return ToView(type);
    }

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
        CancellationToken ct
    )
    {
        var cleanQuery = PageQuery(query, page, pageSize);
        return await store.PatientsPageAsync(clinic, cleanQuery, page, pageSize, ct);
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
        Rules.Identifier(patientId, "Paciente");
        if (customerId <= 0)
            throw new DomainException("Identificador XD inválido.");
        var patient =
            await store.GetPatientAsync(context.ClinicId, patientId, ct) ?? throw new NotFoundException();
        if (!patient.Active)
            throw new DomainException("O paciente está inativo.");
        var customer = await VerifiedCustomer(context.ClinicId, customerId, ct);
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
                "O NIF do paciente difere do cliente XD. Reveja a identificação antes de associar."
            );
        await store.LinkCustomerAsync(Reference(context.ClinicId, patientId, customer), context.ActorId, ct);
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

    /// <summary>
    /// Brings XD customers in without duplicating or merging records: a matching NIF links the existing
    /// patient, and anything uncertain is left for the reception instead of failing the whole import.
    /// </summary>
    public async Task<XdSyncResult> SyncAllXdCustomersAsync(ClinicContext context, CancellationToken ct)
    {
        if (!xd.Capabilities.CustomerRead)
            return new XdSyncResult(0, 0, 0);

        var allXd = await xd.GetAllCustomersAsync(ct);
        var existingKeys = (
            await store.GetLinkedCustomerKeysAsync(context.ClinicId, xd.ConnectionId, ct)
        ).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var plan = await PlanXdImportAsync(context.ClinicId, allXd, existingKeys, ct);

        var now = clock.GetUtcNow();
        var toAdd = BuildPatientReferencesFromXd(
            context.ClinicId,
            await store.GetOrganizationIdAsync(context.ClinicId, ct),
            plan.ToCreate,
            existingKeys,
            now
        );
        await store.AddPatientsBatchAsync(toAdd, context.ActorId, ct);
        await store.LinkCustomersAsync(
            plan.ToLink.Select(x => Reference(context.ClinicId, x.Patient, x.Customer)).ToList(),
            context.ActorId,
            ct
        );
        var contacts = await SyncXdContactsAsync(context, allXd, ct);
        return new XdSyncResult(
            toAdd.Count,
            plan.AlreadyLinked,
            allXd.Count,
            plan.ToLink.Count,
            plan.NeedsReview,
            allXd.Count(x => x.Phone is null),
            contacts.Updated,
            contacts.Written,
            contacts.Issues
        );
    }

    public async Task<XdSyncPreview> PreviewXdSyncAsync(ClinicContext context, CancellationToken ct)
    {
        if (!xd.Capabilities.CustomerRead)
            throw new XdNotConfiguredException();
        var allXd = await xd.GetAllCustomersAsync(ct);
        var existingKeys = (
            await store.GetLinkedCustomerKeysAsync(context.ClinicId, xd.ConnectionId, ct)
        ).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var plan = await PlanXdImportAsync(context.ClinicId, allXd, existingKeys, ct);
        var appOnly = await store.PatientsNotInXdAsync(context.ClinicId, xd.ConnectionId, 1, 1, ct);
        return new(
            plan.ToCreate.Count,
            plan.ToLink.Count,
            plan.NeedsReview,
            plan.AlreadyLinked,
            allXd.Count,
            allXd.Count(x => x.Phone is null),
            // Records about to be linked by NIF are not "only in the app".
            Math.Max(0, appOnly.TotalCount - plan.ToLink.Count)
        );
    }

    public Task<PagedResult<PatientView>> PatientsNotInXdAsync(
        ClinicContext context,
        int page,
        int pageSize,
        CancellationToken ct
    )
    {
        if (!xd.Capabilities.CustomerRead)
            throw new XdNotConfiguredException();
        PageQuery(null, page, pageSize);
        return store.PatientsNotInXdAsync(context.ClinicId, xd.ConnectionId, page, pageSize, ct);
    }

    public Task<IReadOnlyList<XdContactIssueView>> XdContactIssuesAsync(Guid clinic, CancellationToken ct) =>
        store.XdContactIssuesAsync(clinic, ct);

    public Task ResolveXdContactIssueAsync(
        ClinicContext context,
        Guid id,
        bool useXd,
        CancellationToken ct
    ) => store.ResolveXdContactIssueAsync(context, id, useXd, ct);

    private sealed record XdImportPlan(
        List<XdCustomer> ToCreate,
        List<(Guid Patient, XdCustomer Customer)> ToLink,
        int NeedsReview,
        int AlreadyLinked
    );

    private async Task<XdImportPlan> PlanXdImportAsync(
        Guid clinic,
        IReadOnlyList<XdCustomer> allXd,
        HashSet<string> existingKeys,
        CancellationToken ct
    )
    {
        var linkedIds = await store.GetLinkedCustomerIdsAsync(clinic, xd.ConnectionId, ct);
        var erasedIds = await store.GetErasedCustomerIdsAsync(clinic, xd.ConnectionId, ct);
        var local = await store.GetXdMatchCandidatesAsync(clinic, ct);
        var byTax = local
            .Where(x => x.TaxNumber is not null)
            .GroupBy(x => x.TaxNumber!)
            .ToDictionary(g => g.Key, g => g.First());
        var phones = local
            .Where(x => x.Active && !x.Linked)
            .Select(x => PhoneKey(x.Phone))
            .OfType<string>()
            .ToHashSet();

        var toCreate = new List<XdCustomer>();
        var toLink = new List<(Guid Patient, XdCustomer Customer)>();
        var seenTax = new HashSet<string>();
        var needsReview = 0;
        foreach (var customer in allXd.Where(c => !linkedIds.Contains(c.Id) && !erasedIds.Contains(c.Id)))
        {
            var tax = SafeTaxNumber(customer.TaxNumber);
            if (tax is null)
            {
                if (PhoneKey(customer.Phone) is { } phone && phones.Contains(phone))
                    needsReview++;
                else
                    toCreate.Add(customer);
            }
            else if (!seenTax.Add(tax))
                needsReview++;
            else if (!byTax.TryGetValue(tax, out var match))
                toCreate.Add(customer);
            else if (match.Active && !match.Linked && existingKeys.Add(customer.Key))
                toLink.Add((match.PatientId, customer));
            else
                needsReview++;
        }

        return new(toCreate, toLink, needsReview, linkedIds.Count);
    }

    private async Task<(int Updated, int Written, int Issues)> SyncXdContactsAsync(
        ClinicContext context,
        IReadOnlyList<XdCustomer> allXd,
        CancellationToken ct
    )
    {
        var customers = allXd.ToDictionary(x => x.Id);
        var canWrite = xd.Capabilities.CustomerWrite;
        var changed = new List<XdContactState>();
        var (updated, written, issues) = (0, 0, 0);
        foreach (var link in await store.GetXdContactLinksAsync(context.ClinicId, xd.ConnectionId, ct))
        {
            // A missing or re-used customer tells nothing about this person's contacts.
            if (!customers.TryGetValue(link.CustomerId, out var customer) || customer.Key != link.CustomerKey)
                continue;
            foreach (var field in new[] { XdContactField.Phone, XdContactField.Email })
            {
                var state =
                    link.States.FirstOrDefault(x => x.Field == field)
                    ?? new XdContactState(context.ClinicId, link.ReferenceId, field);
                var before = state.Fingerprint();
                var app = field == XdContactField.Phone ? link.Phone : link.Email;
                var fromXd = field == XdContactField.Phone ? customer.Phone : customer.Email;
                var action = state.Reconcile(app, fromXd, customer.SyncStamp, canWrite);
                if (action == XdContactAction.TakeFromXd)
                {
                    if (
                        await store.ApplyXdContactAsync(
                            context,
                            link.PatientId,
                            field,
                            app,
                            fromXd!,
                            state,
                            ct
                        )
                    )
                        updated++;
                    continue;
                }
                if (action == XdContactAction.WriteToXd)
                {
                    state.BeginWrite(fromXd, app!, customer.SyncStamp);
                    await store.SaveXdContactStatesAsync([state], ct);
                    try
                    {
                        var result = await xd.WriteCustomerContactAsync(
                            customer.Id,
                            customer.Key,
                            field,
                            fromXd,
                            app!,
                            ct
                        );
                        switch (result.Outcome)
                        {
                            case XdContactWriteOutcome.Written:
                                state.WriteConfirmed(result.Stamp);
                                await store.AuditXdContactWriteAsync(context, link.PatientId, field, ct);
                                written++;
                                break;
                            case XdContactWriteOutcome.NotWritable:
                                state.WriteNotPossible(fromXd);
                                break;
                            default:
                                state.WriteRefused();
                                break;
                        }
                        await store.SaveXdContactStatesAsync([state], ct);
                    }
                    catch (XdUnavailableException)
                    {
                        // The outcome is unknown and recorded: the next pass reads the XD before doing anything.
                        // Stop writing for now, without giving up on what can still be read.
                        canWrite = false;
                    }
                    continue;
                }
                if (state.Fingerprint() != before)
                    changed.Add(state);
            }
        }
        await store.SaveXdContactStatesAsync(changed, ct);
        issues = (await store.XdContactIssuesAsync(context.ClinicId, ct)).Count;
        return (updated, written, issues);
    }

    private static string? SafeTaxNumber(string? value)
    {
        try
        {
            return Patient.NormalizeTaxNumber(value);
        }
        catch (DomainException)
        {
            return null;
        }
    }

    // Formats differ between the two systems: +351 912..., 912 ... and 912... are the same phone.
    private static string? PhoneKey(string? phone)
    {
        var digits = string.Concat((phone ?? "").Where(char.IsAsciiDigit));
        return digits.Length < 9 ? null : digits[^9..];
    }

    private List<(Patient patient, ExternalCustomerReference reference)> BuildPatientReferencesFromXd(
        Guid clinicId,
        Guid organizationId,
        IEnumerable<XdCustomer> customers,
        HashSet<string> existingKeys,
        DateTimeOffset now
    )
    {
        var toAdd = new List<(Patient patient, ExternalCustomerReference reference)>();
        foreach (var c in customers)
        {
            var patient = SafePatientFromXd(organizationId, c, now);
            var baseKey = string.IsNullOrWhiteSpace(c.Key) ? c.Id.ToString() : c.Key.Trim();
            var key = baseKey;
            var counter = 1;
            while (existingKeys.Contains(key))
            {
                key = $"{baseKey}_{c.Id}_{counter++}";
            }

            existingKeys.Add(key);

            var reference = new ExternalCustomerReference(
                clinicId,
                patient.Id,
                xd.ConnectionId,
                c.Id,
                key,
                now
            );
            toAdd.Add((patient, reference));
        }

        return toAdd;
    }

    private static Patient SafePatientFromXd(Guid clinicId, XdCustomer customer, DateTimeOffset now)
    {
        var rawName = (customer.Name ?? "").Trim();
        var name =
            rawName.Length > 0 ? (rawName.Length > 100 ? rawName[..100] : rawName) : $"Cliente {customer.Id}";

        string? email = null;
        if (!string.IsNullOrWhiteSpace(customer.Email))
        {
            var trimmedEmail = customer.Email.Trim();
            if (
                trimmedEmail.Length <= 254
                && System.Net.Mail.MailAddress.TryCreate(trimmedEmail, out var parsed)
                && parsed.Address == trimmedEmail
                && parsed.Host.Contains('.')
            )
            {
                email = trimmedEmail;
            }
        }

        string? phone = null;
        if (!string.IsNullOrWhiteSpace(customer.Phone))
        {
            var trimmedPhone = customer.Phone.Trim();
            phone = trimmedPhone.Length > 30 ? trimmedPhone[..30] : trimmedPhone;
        }

        string? vat = null;
        if (!string.IsNullOrWhiteSpace(customer.TaxNumber))
        {
            var trimmedVat = customer.TaxNumber.Trim();
            vat = trimmedVat.Length > 30 ? trimmedVat[..30] : trimmedVat;
        }

        return new Patient(clinicId, name, now, email, phone, vat);
    }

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

    public async Task<ServiceView> CreateServiceAsync(
        ClinicContext context,
        CreateService request,
        CancellationToken ct
    )
    {
        var service = request.ToEntity(context.ClinicId);
        await store.AddServiceAsync(service, context.ActorId, ct);
        return service.ToDto();
    }

    public async Task<PractitionerView> CreatePractitionerAsync(
        ClinicContext context,
        CreatePractitioner request,
        CancellationToken ct
    )
    {
        var practitioner = request.ToEntity(context.ClinicId);
        await store.AddPractitionerAsync(practitioner, context.ActorId, ct);
        return practitioner.ToDto();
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

    public async Task<IReadOnlyList<ServiceView>> ListServicesAsync(Guid clinic, CancellationToken ct) =>
        await store.ListServicesAsync(clinic, ct);

    public async Task<IReadOnlyList<PractitionerView>> ListPractitionersAsync(
        Guid clinic,
        CancellationToken ct
    ) => await store.ListPractitionersAsync(clinic, ct);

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
    )
    {
        query = Rules.Text(query, 100, "Pesquisa");
        if (query.Length < 2 || afterId < 0)
            throw new DomainException("Pesquisa XD: mínimo 2 caracteres e cursor não negativo.");
        return xd.SearchCustomersAsync(query, afterId ?? 0, ct);
    }

    public Task<IReadOnlyList<XdEmployee>> GetXdEmployeesAsync(CancellationToken ct) =>
        xd.GetEmployeesAsync(ct);

    public async Task<CashMovementView> AddCashMovementAsync(
        ClinicContext context,
        CreateCashMovement request,
        CancellationToken ct
    )
    {
        var movement = CashMovement.Create(
            context.ClinicId,
            request.Type,
            request.Method,
            request.Amount,
            request.Description,
            context.ActorId,
            clock.GetUtcNow(),
            request.AppointmentId,
            request.PatientId
        );
        return await store.AddCashMovementAsync(context, movement, ct);
    }

    private DateOnly CashDate(string? value, TimeZoneInfo zone)
    {
        if (value is null)
            return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zone).DateTime);
        if (
            !DateOnly.TryParseExact(
                value,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var date
            )
        )
            throw new DomainException("Indique a data no formato AAAA-MM-DD.");
        return date;
    }

    public async Task<CashRegisterSummary> GetDailyCashRegisterAsync(
        Guid clinic,
        string? dateString,
        CancellationToken ct
    )
    {
        var ws = await store.GetWorkspaceAsync(clinic, ct);
        var tz = TimeZoneInfo.FindSystemTimeZoneById(ws.TimeZone);
        var date = CashDate(dateString, tz);

        var dayStartLocal = date.ToDateTime(TimeOnly.MinValue);
        var dayEndLocal = date.ToDateTime(TimeOnly.MaxValue);

        var fromUtc = new DateTimeOffset(dayStartLocal, tz.GetUtcOffset(dayStartLocal)).ToUniversalTime();
        var toUtc = new DateTimeOffset(dayEndLocal, tz.GetUtcOffset(dayEndLocal)).ToUniversalTime();

        var movements = await store.ListCashMovementsAsync(clinic, fromUtc, toUtc, ct);

        // A voided sale gives the money back by method, so card and MB Way totals must drop too,
        // not only the cash drawer: the blind close compares against these figures.
        decimal Received(PaymentMethod method) =>
            movements.Where(m => m.Type == CashMovementType.Income && m.Method == method).Sum(m => m.Amount)
            - movements.Where(m => IsSaleVoid(m) && m.Method == method).Sum(m => m.Amount);
        static bool IsSaleVoid(CashMovementView m) => m.Type == CashMovementType.Expense && m.SaleId != null;

        var cashIncome = Received(PaymentMethod.Cash);
        var cardIncome = Received(PaymentMethod.Card);
        var mbWayIncome = Received(PaymentMethod.MbWay);
        var transferIncome = Received(PaymentMethod.BankTransfer);
        var otherIncome = Received(PaymentMethod.Other);
        var totalIncome = cashIncome + cardIncome + mbWayIncome + transferIncome + otherIncome;

        var totalFloat = movements.Where(m => m.Type == CashMovementType.Float).Sum(m => m.Amount);
        var totalExpense = movements
            .Where(m => m.Type == CashMovementType.Expense && !IsSaleVoid(m))
            .Sum(m => m.Amount);
        var totalWithdrawal = movements.Where(m => m.Type == CashMovementType.Withdrawal).Sum(m => m.Amount);

        var cashFloat = movements
            .Where(m => m.Type == CashMovementType.Float && m.Method == PaymentMethod.Cash)
            .Sum(m => m.Amount);
        var cashExpense = movements
            .Where(m =>
                m.Type == CashMovementType.Expense && !IsSaleVoid(m) && m.Method == PaymentMethod.Cash
            )
            .Sum(m => m.Amount);
        var cashWithdrawal = movements
            .Where(m => m.Type == CashMovementType.Withdrawal && m.Method == PaymentMethod.Cash)
            .Sum(m => m.Amount);
        var expectedCashDrawer = cashFloat + cashIncome - cashExpense - cashWithdrawal;

        return new CashRegisterSummary(
            date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            cashIncome,
            cardIncome,
            mbWayIncome,
            transferIncome,
            otherIncome,
            totalIncome,
            totalFloat,
            totalExpense,
            totalWithdrawal,
            expectedCashDrawer,
            movements
        );
    }

    public async Task<CashReconciliationReport> GetCashReconciliationAsync(
        Guid clinic,
        string? dateString,
        CancellationToken ct
    )
    {
        var summary = await GetDailyCashRegisterAsync(clinic, dateString, ct);
        var date = DateOnly.ParseExact(summary.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture);

        IReadOnlyList<XdMethodTotal> xdTotals = [];
        IReadOnlyList<XdEmployeeDailyTotal> xdEmployeeTotals = [];
        var xdConnected = false;
        try
        {
            if (xd.Capabilities.Documents)
            {
                xdTotals = await xd.GetDailyTotalsAsync(date, ct);
                xdEmployeeTotals = await xd.GetDailyTotalsByEmployeeAsync(date, ct);
                xdConnected = true;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            xdConnected = false;
        }

        var xdTotal = xdTotals.Sum(x => x.Total);
        var diff = summary.TotalIncome - xdTotal;

        var discrepancies = new List<string>();
        if (xdConnected)
        {
            if (diff > 0)
                discrepancies.Add(
                    $"Registado no GabineteFlow valor superior ao emitido no XD em {diff:N2} €."
                );
            else if (diff < 0)
                discrepancies.Add(
                    $"Emitido no XD valor superior ao registado no GabineteFlow em {Math.Abs(diff):N2} €."
                );
        }
        else
        {
            discrepancies.Add("A ligação ao XD não está ativa ou não foi possível obter os totais emitidos.");
        }

        return new CashReconciliationReport(
            summary.Date,
            summary,
            xdConnected,
            xdTotal,
            xdTotals,
            diff,
            discrepancies,
            xdEmployeeTotals
        );
    }

    public async Task<BlindCashCloseResult> PerformBlindCashCloseAsync(
        ClinicContext context,
        BlindCashCloseRequest request,
        CancellationToken ct
    )
    {
        if (
            request.CountedCash < 0
            || request.CountedCard < -999999999.99m
            || request.CountedMbWay < -999999999.99m
            || request.CountedCash > 999999999.99m
            || request.CountedCard > 999999999.99m
            || request.CountedMbWay > 999999999.99m
            || request.Notes?.Length > 1000
        )
            throw new DomainException(
                "Indique numerário não negativo, totais eletrónicos entre -999 999 999,99 e 999 999 999,99 e observações até 1000 caracteres."
            );
        var recon = await GetCashReconciliationAsync(context.ClinicId, request.Date, ct);
        var sum = recon.GabineteSummary;
        var closureDate = DateOnly.ParseExact(sum.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (await store.GetOpenCashClosureAsync(context.ClinicId, closureDate, ct) is not null)
            throw new ConflictException(CashClosureAlreadyClosed);

        var countedCash = decimal.Round(request.CountedCash, 2);
        var countedCard = decimal.Round(request.CountedCard, 2);
        var countedMbWay = decimal.Round(request.CountedMbWay, 2);
        var totalCounted = countedCash + countedCard + countedMbWay;

        var expectedCash = sum.ExpectedCashDrawer;
        var expectedCard = sum.TotalCardIncome;
        var expectedMbWay = sum.TotalMbWayIncome;
        var expectedTotal = expectedCash + expectedCard + expectedMbWay;

        var cashDiff = countedCash - expectedCash;
        var totalDiff = totalCounted - expectedTotal;

        string status;
        var differences = new[] { cashDiff, countedCard - expectedCard, countedMbWay - expectedMbWay };
        if (differences.All(d => d == 0))
            status = "Exato";
        else if (differences.Any(d => d < 0) && differences.Any(d => d > 0))
            status = "Divergente";
        else if (differences.Any(d => d < 0))
            status = "Quebra";
        else
            status = "Sobra";

        var closedAt = clock.GetUtcNow();
        var closedBy = string.IsNullOrWhiteSpace(context.ActorId) ? "Receção" : context.ActorId;

        // Saved before the expected values are returned: a count cannot be redone to match them.
        var closure = new CashClosure(
            context.ClinicId,
            closureDate,
            closedBy,
            closedAt,
            countedCash,
            countedCard,
            countedMbWay,
            expectedCash,
            expectedCard,
            expectedMbWay,
            status,
            string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim()
        );
        await store.AddCashClosureAsync(closure, context.ActorId, CashClosureAlreadyClosed, ct);
        return ClosureResult(closure, recon);
    }

    private const string CashClosureAlreadyClosed =
        "O fecho deste dia já foi registado. Para o corrigir, um administrador tem de o reabrir.";

    public async Task<BlindCashCloseResult?> GetCashClosureAsync(
        Guid clinic,
        string date,
        CancellationToken ct
    )
    {
        var day = await ClosureDayAsync(clinic, date, ct);
        var closure = await store.GetOpenCashClosureAsync(clinic, day, ct);
        return closure is null
            ? null
            : ClosureResult(closure, await GetCashReconciliationAsync(clinic, date, ct));
    }

    public async Task ReopenCashClosureAsync(
        ClinicContext context,
        string date,
        ReopenCashClosure request,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(request.Reason))
            throw new DomainException("Indique o motivo da reabertura.");
        var day = await ClosureDayAsync(context.ClinicId, date, ct);
        await store.ReopenCashClosureAsync(context, day, request.Reason.Trim(), clock.GetUtcNow(), ct);
    }

    private async Task<DateOnly> ClosureDayAsync(Guid clinic, string date, CancellationToken ct)
    {
        var workspace = await store.GetWorkspaceAsync(clinic, ct);
        return CashDate(date, TimeZoneInfo.FindSystemTimeZoneById(workspace.TimeZone));
    }

    // Always the saved figures, even if movements changed afterwards; the reconciliation is today's reading.
    private static BlindCashCloseResult ClosureResult(CashClosure x, CashReconciliationReport reconciliation)
    {
        var counted = x.CountedCash + x.CountedCard + x.CountedMbWay;
        var expected = x.ExpectedCash + x.ExpectedCard + x.ExpectedMbWay;
        return new(
            x.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            x.ClosedBy,
            x.ClosedAt,
            x.CountedCash,
            x.CountedCard,
            x.CountedMbWay,
            counted,
            x.ExpectedCash,
            x.ExpectedCard,
            x.ExpectedMbWay,
            expected,
            x.CountedCash - x.ExpectedCash,
            counted - expected,
            x.Status,
            x.Notes,
            reconciliation
        );
    }

    public async Task<ActivityReport> GetActivityReportAsync(
        Guid clinic,
        string from,
        string to,
        CancellationToken ct
    )
    {
        var start = ParseInstant(from);
        var end = ParseInstant(to);
        if (end <= start || end - start > TimeSpan.FromDays(32))
            throw new DomainException("Indique um intervalo positivo até 32 dias.");
        var result = await store.GetActivityReportAsync(clinic, start, end, ct);
        return result with { From = from, To = to };
    }

    public async Task<ClinicalRecordView> AddClinicalRecordAsync(
        ClinicContext context,
        Guid patientId,
        CreateClinicalRecord request,
        CancellationToken ct
    )
    {
        Rules.Identifier(patientId, "Paciente");
        Rules.Identifier(request.PractitionerId, "Profissional");

        var patient =
            await store.GetPatientAsync(context.ClinicId, patientId, ct) ?? throw new NotFoundException();
        if (!patient.Active)
            throw new DomainException("O paciente encontra-se inativo.");

        var practitioner =
            await store.GetPractitionerAsync(context.ClinicId, request.PractitionerId, ct)
            ?? throw new NotFoundException();
        if (!practitioner.Active)
            throw new DomainException("O profissional selecionado encontra-se inativo.");

        if (request.AppointmentId.HasValue)
        {
            var apt =
                await store.GetAppointmentAsync(context.ClinicId, request.AppointmentId.Value, ct)
                ?? throw new NotFoundException();
            if (apt.PatientId != patientId)
                throw new DomainException("A consulta indicada não pertence a este paciente.");
        }

        var now = clock.GetUtcNow();
        var record = ClinicalRecord.Create(
            context.ClinicId,
            patientId,
            practitioner.Id,
            practitioner.Name,
            request.Type,
            request.Title,
            request.Notes,
            request.Diagnosis,
            request.Prescription,
            request.IsConfidential,
            request.RecordedAt ?? now,
            now,
            context.ActorId,
            request.AppointmentId
        );

        await store.AddClinicalRecordAsync(record, context.ActorId, ct);
        return record.ToDto();
    }

    public async Task<ClinicalRecordView> UpdateClinicalRecordAsync(
        ClinicContext context,
        Guid patientId,
        Guid recordId,
        UpdateClinicalRecord request,
        CancellationToken ct
    )
    {
        Rules.Identifier(patientId, "Paciente");
        Rules.Identifier(recordId, "Registo Clínico");

        var record =
            await store.GetClinicalRecordAsync(context.ClinicId, recordId, ct)
            ?? throw new NotFoundException();
        if (record.PatientId != patientId)
            throw new DomainException("A nota clínica não pertence ao paciente indicado.");

        if (request.Version < 1 || record.Version != request.Version)
            throw new StaleVersionException();
        var now = clock.GetUtcNow();
        record.Update(
            request.Type,
            request.Title,
            request.Notes,
            request.Diagnosis,
            request.Prescription,
            request.IsConfidential,
            now
        );

        await store.UpdateClinicalRecordAsync(record, context.ActorId, ct);
        return record.ToDto();
    }

    public async Task<IReadOnlyList<ClinicalRecordView>> GetPatientClinicalTimelineAsync(
        ClinicContext context,
        Guid patientId,
        CancellationToken ct
    )
    {
        Rules.Identifier(patientId, "Paciente");
        var patient =
            await store.GetPatientAsync(context.ClinicId, patientId, ct) ?? throw new NotFoundException();

        return await store.ListClinicalRecordsByPatientAsync(
            context.ClinicId,
            patientId,
            includeConfidential: true,
            ct
        );
    }
}
