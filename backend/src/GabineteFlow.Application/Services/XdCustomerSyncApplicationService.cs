using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Application.Services;

public sealed class XdCustomerSyncApplicationService(
    IClinicRepository store,
    IXdIntegrationService xd,
    TimeProvider clock
)
{
    /// <summary>
    /// Brings XD customers in without duplicating or merging records: a matching NIF links the existing
    /// patient, and anything uncertain is left for the reception instead of failing the whole import.
    /// </summary>
    public async Task<XdSyncResult> SyncAllXdCustomersAsync(ClinicContext context, CancellationToken ct)
    {
        if (!xd.Capabilities.CustomerRead)
            return new XdSyncResult(0, 0, 0);

        var organizationId = await store.GetOrganizationIdAsync(context.ClinicId, ct);
        var leaseOwner = $"{context.ActorId}:{Guid.NewGuid():N}";
        if (leaseOwner.Length > 100)
            leaseOwner = leaseOwner[..100];
        if (
            !await store.TryAcquireXdSyncLeaseAsync(
                organizationId,
                xd.ConnectionId,
                leaseOwner,
                TimeSpan.FromMinutes(10),
                ct
            )
        )
            throw new ConflictException(
                "Já existe uma sincronização XD em curso para esta ligação. Aguarde a conclusão e tente novamente."
            );

        try
        {
            var allXd = await xd.GetAllCustomersAsync(ct);
            var existingKeys = (
                await store.GetLinkedCustomerKeysAsync(context.ClinicId, xd.ConnectionId, ct)
            ).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var plan = await PlanXdImportAsync(context.ClinicId, allXd, existingKeys, ct);

            var now = clock.GetUtcNow();
            var toAdd = BuildPatientReferencesFromXd(
                context.ClinicId,
                organizationId,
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
        finally
        {
            await store.ReleaseXdSyncLeaseAsync(
                organizationId,
                xd.ConnectionId,
                leaseOwner,
                CancellationToken.None
            );
        }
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
    ) => store.ResolveXdContactIssueAsync(context, id, useXd, null, ct);

    public Task ResolveXdContactIssueAsync(
        ClinicContext context,
        Guid id,
        bool useXd,
        int? version,
        CancellationToken ct
    ) => store.ResolveXdContactIssueAsync(context, id, useXd, version, ct);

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

    private static void PageQuery(string? query, int page, int pageSize)
    {
        if (query?.Length > 100 || page is < 1 or > 10000 || pageSize is < 1 or > 100)
            throw new DomainException("Pesquisa ou paginação inválida.");
    }
}
