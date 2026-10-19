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

public sealed class ClinicApplication(IClinicRepository store, IXdIntegrationService xd, TimeProvider clock)
    : IClinicApplicationService
{
    private readonly AppointmentApplication appointments = new(store, clock);

    private async Task ValidateType(Guid clinic, Guid? typeId, string kind, CancellationToken ct)
    {
        if (typeId is null)
            return;
        var type = await store.GetCatalogTypeAsync(clinic, typeId.Value, ct);
        if (type is null || type.Kind != kind)
            throw new DomainException("O tipo selecionado não pertence a este catálogo do gabinete.");
    }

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
    )
    {
        await ValidateType(context.ClinicId, request.TypeId, "Service", ct);
        return (await store.UpdateServiceAsync(context, id, request, ct)).ToDto();
    }

    public async Task<PractitionerView> UpdatePractitionerAsync(
        ClinicContext context,
        Guid id,
        UpdatePractitioner request,
        CancellationToken ct
    )
    {
        await ValidateType(context.ClinicId, request.TypeId, "Practitioner", ct);
        return (await store.UpdatePractitionerAsync(context, id, request, ct)).ToDto();
    }

    public async Task<IReadOnlyList<CatalogTypeView>> ListCatalogTypesAsync(
        Guid clinic,
        CancellationToken ct
    ) =>
        (await store.ListCatalogTypesAsync(clinic, ct))
            .Select(x => new CatalogTypeView(x.Id, x.Kind, x.Name, x.Version))
            .ToList();

    public async Task<CatalogTypeView> CreateCatalogTypeAsync(
        ClinicContext context,
        CreateCatalogType request,
        CancellationToken ct
    )
    {
        var type = new CatalogType(context.ClinicId, request.Kind, request.Name);
        await store.AddCatalogTypeAsync(type, context.ActorId, ct);
        return new(type.Id, type.Kind, type.Name, type.Version);
    }

    public async Task<CatalogTypeView> UpdateCatalogTypeAsync(
        ClinicContext context,
        Guid id,
        UpdateCatalogType request,
        CancellationToken ct
    )
    {
        var type = await store.UpdateCatalogTypeAsync(context, id, request, ct);
        return new(type.Id, type.Kind, type.Name, type.Version);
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
        if (xd.Capabilities.CustomerRead && cleanQuery.Length >= 2)
        {
            await SyncMatchingXdCustomersAsync(clinic, cleanQuery, ct);
        }

        var result = await store.PatientsPageAsync(clinic, cleanQuery, page, pageSize, ct);
        return result.Map(x => x.ToDto());
    }

    public async Task<PagedResult<ServiceView>> ServicesPageAsync(
        Guid clinic,
        string? query,
        int page,
        int pageSize,
        CancellationToken ct
    )
    {
        var result = await store.ServicesPageAsync(
            clinic,
            PageQuery(query, page, pageSize),
            page,
            pageSize,
            ct
        );
        return result.Map(x => x.ToDto());
    }

    public async Task<PagedResult<PractitionerView>> PractitionersPageAsync(
        Guid clinic,
        string? query,
        int page,
        int pageSize,
        CancellationToken ct
    )
    {
        var result = await store.PractitionersPageAsync(
            clinic,
            PageQuery(query, page, pageSize),
            page,
            pageSize,
            ct
        );
        return result.Map(x => x.ToDto());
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
        ExternalCustomerReference? reference = null;

        if (xd.Capabilities.CustomerWrite)
        {
            try
            {
                var xdCustomer = await xd.CreateCustomerAsync(
                    patient.Name,
                    patient.Email,
                    patient.Phone,
                    patient.TaxNumber,
                    ct
                );
                reference = Reference(context.ClinicId, patient.Id, xdCustomer);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Fallback: never block local patient registration if XD write fails
            }
        }

        await store.AddPatientAsync(patient, reference, context, ct);
        return patient.ToDto();
    }

    public async Task<PatientView> ImportPatientAsync(
        ClinicContext context,
        int customerId,
        CancellationToken ct
    )
    {
        var customer = await VerifiedCustomer(customerId, ct);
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
        var customer = await VerifiedCustomer(customerId, ct);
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

    private async Task<XdCustomer> VerifiedCustomer(int id, CancellationToken ct)
    {
        if (id <= 0)
            throw new DomainException("Identificador XD inválido.");
        var customer = await xd.GetCustomerAsync(id, ct) ?? throw new NotFoundException();
        if (customer.Inactive)
            throw new ConflictException("O cliente XD está inativo.");
        return customer;
    }

    public async Task<XdSyncResult> SyncAllXdCustomersAsync(ClinicContext context, CancellationToken ct)
    {
        if (!xd.Capabilities.CustomerRead)
            return new XdSyncResult(0, 0, 0);

        var allXd = await xd.GetAllCustomersAsync(ct);
        var linkedIds = await store.GetLinkedCustomerIdsAsync(context.ClinicId, xd.ConnectionId, ct);
        var existingKeys = (
            await store.GetLinkedCustomerKeysAsync(context.ClinicId, xd.ConnectionId, ct)
        ).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var unlinked = allXd.Where(c => !linkedIds.Contains(c.Id)).ToList();
        var now = clock.GetUtcNow();
        var toAdd = BuildPatientReferencesFromXd(
            context.ClinicId,
            await store.GetOrganizationIdAsync(context.ClinicId, ct),
            unlinked,
            existingKeys,
            now
        );

        await store.AddPatientsBatchAsync(toAdd, context.ActorId, ct);
        return new XdSyncResult(toAdd.Count, linkedIds.Count, allXd.Count);
    }

    private async Task SyncMatchingXdCustomersAsync(Guid clinic, string query, CancellationToken ct)
    {
        try
        {
            var xdCustomers = await xd.SearchCustomersAsync(query, 0, ct);
            if (xdCustomers.Count == 0)
                return;

            var linkedIds = await store.GetLinkedCustomerIdsAsync(clinic, xd.ConnectionId, ct);
            var unlinked = xdCustomers.Where(c => !linkedIds.Contains(c.Id)).ToList();
            if (unlinked.Count == 0)
                return;

            var existingKeys = (
                await store.GetLinkedCustomerKeysAsync(clinic, xd.ConnectionId, ct)
            ).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var now = clock.GetUtcNow();
            var toAdd = BuildPatientReferencesFromXd(
                clinic,
                await store.GetOrganizationIdAsync(clinic, ct),
                unlinked,
                existingKeys,
                now
            );

            await store.AddPatientsBatchAsync(toAdd, "xd-live-search", ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Fail open: never break local search if XD is slow or temporarily unreachable
        }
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
        await ValidateType(context.ClinicId, request.TypeId, "Service", ct);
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
        await ValidateType(context.ClinicId, request.TypeId, "Practitioner", ct);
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
        var reference = await store.GetReferenceAsync(clinic, appointment.PatientId, ct);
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

        var patient =
            await store.GetPatientAsync(clinic, appointment.PatientId, ct) ?? throw new NotFoundException();
        var payment = await store.GetAppointmentPaymentAsync(clinic, id, ct);
        return new(appointment, info, new(patient.Phone, patient.Email), payment);
    }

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

    public async Task<PatientView> GetPatientAsync(Guid clinic, Guid id, CancellationToken ct) =>
        (await store.GetPatientAsync(clinic, id, ct) ?? throw new NotFoundException()).ToDto();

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
        if (xd.Capabilities.CustomerRead && cleanQuery.Length >= 2)
        {
            await SyncMatchingXdCustomersAsync(clinic, cleanQuery, ct);
        }

        return (await store.SearchPatientsAsync(clinic, cleanQuery, page ?? 1, ct))
            .Select(x => x.ToDto())
            .ToList();
    }

    public async Task<IReadOnlyList<ServiceView>> ListServicesAsync(Guid clinic, CancellationToken ct) =>
        (await store.ListServicesAsync(clinic, ct)).Select(x => x.ToDto()).ToList();

    public async Task<IReadOnlyList<PractitionerView>> ListPractitionersAsync(
        Guid clinic,
        CancellationToken ct
    ) => (await store.ListPractitionersAsync(clinic, ct)).Select(x => x.ToDto()).ToList();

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

    public async Task<CashRegisterSummary> GetDailyCashRegisterAsync(
        Guid clinic,
        string? dateString,
        CancellationToken ct
    )
    {
        if (!DateOnly.TryParse(dateString, CultureInfo.InvariantCulture, out var date))
            date = DateOnly.FromDateTime(clock.GetUtcNow().DateTime);

        var ws = await store.GetWorkspaceAsync(clinic, ct);
        var tz = TimeZoneInfo.FindSystemTimeZoneById(ws.TimeZone);

        var dayStartLocal = date.ToDateTime(TimeOnly.MinValue);
        var dayEndLocal = date.ToDateTime(TimeOnly.MaxValue);

        var fromUtc = new DateTimeOffset(dayStartLocal, tz.GetUtcOffset(dayStartLocal)).ToUniversalTime();
        var toUtc = new DateTimeOffset(dayEndLocal, tz.GetUtcOffset(dayEndLocal)).ToUniversalTime();

        var movements = await store.ListCashMovementsAsync(clinic, fromUtc, toUtc, ct);

        var cashIncome = movements
            .Where(m => m.Type == CashMovementType.Income && m.Method == PaymentMethod.Cash)
            .Sum(m => m.Amount);
        var cardIncome = movements
            .Where(m => m.Type == CashMovementType.Income && m.Method == PaymentMethod.Card)
            .Sum(m => m.Amount);
        var mbWayIncome = movements
            .Where(m => m.Type == CashMovementType.Income && m.Method == PaymentMethod.MbWay)
            .Sum(m => m.Amount);
        var transferIncome = movements
            .Where(m => m.Type == CashMovementType.Income && m.Method == PaymentMethod.BankTransfer)
            .Sum(m => m.Amount);
        var otherIncome = movements
            .Where(m => m.Type == CashMovementType.Income && m.Method == PaymentMethod.Other)
            .Sum(m => m.Amount);
        var totalIncome = cashIncome + cardIncome + mbWayIncome + transferIncome + otherIncome;

        var totalFloat = movements.Where(m => m.Type == CashMovementType.Float).Sum(m => m.Amount);
        var totalExpense = movements.Where(m => m.Type == CashMovementType.Expense).Sum(m => m.Amount);
        var totalWithdrawal = movements.Where(m => m.Type == CashMovementType.Withdrawal).Sum(m => m.Amount);

        var expectedCashDrawer = totalFloat + cashIncome - totalExpense - totalWithdrawal;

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
        if (!DateOnly.TryParse(dateString, CultureInfo.InvariantCulture, out var date))
            date = DateOnly.FromDateTime(clock.GetUtcNow().DateTime);

        var summary = await GetDailyCashRegisterAsync(clinic, dateString, ct);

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
        var recon = await GetCashReconciliationAsync(context.ClinicId, request.Date, ct);
        var sum = recon.GabineteSummary;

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
        if (Math.Abs(cashDiff) < 0.01m)
            status = "Exato";
        else if (cashDiff < 0)
            status = "Quebra";
        else
            status = "Sobra";

        var closedAt = clock.GetUtcNow();
        var closedBy = string.IsNullOrWhiteSpace(context.ActorId) ? "Receção" : context.ActorId;

        return new BlindCashCloseResult(
            request.Date,
            closedBy,
            closedAt,
            countedCash,
            countedCard,
            countedMbWay,
            totalCounted,
            expectedCash,
            expectedCard,
            expectedMbWay,
            expectedTotal,
            cashDiff,
            totalDiff,
            status,
            request.Notes?.Trim(),
            recon
        );
    }

    public async Task<ActivityReport> GetActivityReportAsync(
        Guid clinic,
        string from,
        string to,
        CancellationToken ct
    )
    {
        var appointments = await ListAppointmentsAsync(clinic, from, to, null, ct);

        var total = appointments.Count;
        var completed = appointments.Count(a => a.Status == AppointmentStatus.Completed);
        var cancelled = appointments.Count(a => a.Status == AppointmentStatus.Cancelled);
        var noShow = appointments.Count(a => a.Status == AppointmentStatus.NoShow);

        var expectedRev = appointments
            .Where(a => a.Status != AppointmentStatus.Cancelled)
            .Sum(a => a.ExpectedPrice);
        var completedRev = appointments
            .Where(a => a.Status == AppointmentStatus.Completed)
            .Sum(a => a.ExpectedPrice);

        var rate = total > 0 ? (double)completed / total * 100.0 : 0.0;

        var byPractitioner = appointments
            .GroupBy(a => (a.PractitionerId, a.PractitionerName))
            .Select(g => new PractitionerActivity(
                g.Key.PractitionerId,
                g.Key.PractitionerName,
                g.Count(),
                g.Count(a => a.Status == AppointmentStatus.Completed),
                g.Count(a => a.Status == AppointmentStatus.Cancelled),
                g.Count(a => a.Status == AppointmentStatus.NoShow),
                g.Where(a => a.Status == AppointmentStatus.Completed).Sum(a => a.ExpectedPrice),
                g.Where(a => a.Status != AppointmentStatus.Cancelled).Sum(a => a.ExpectedPrice)
            ))
            .OrderByDescending(p => p.CompletedRevenue)
            .ToList();

        var byService = appointments
            .GroupBy(a => (a.ServiceId, a.ServiceName))
            .Select(g => new ServiceActivity(
                g.Key.ServiceId,
                g.Key.ServiceName,
                g.Count(),
                g.Count(a => a.Status == AppointmentStatus.Completed),
                g.Where(a => a.Status == AppointmentStatus.Completed).Sum(a => a.ExpectedPrice),
                g.Where(a => a.Status != AppointmentStatus.Cancelled).Sum(a => a.ExpectedPrice)
            ))
            .OrderByDescending(s => s.CompletedRevenue)
            .ToList();

        return new ActivityReport(
            from,
            to,
            total,
            completed,
            cancelled,
            noShow,
            expectedRev,
            completedRev,
            Math.Round(rate, 1),
            byPractitioner,
            byService
        );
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

        var records = await store.ListClinicalRecordsByPatientAsync(
            context.ClinicId,
            patientId,
            includeConfidential: true,
            ct
        );
        return records.Select(r => r.ToDto()).ToList();
    }
}
