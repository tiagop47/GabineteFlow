using System.Security.Cryptography;
using System.Text.Json;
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
    // A browser can compare plans without receiving any contact values or a guessable digest of them.
    private static readonly byte[] PlanKey = RandomNumberGenerator.GetBytes(32);

    /// <summary>
    /// Brings XD customers in without duplicating or merging records: a matching NIF links the existing
    /// patient, and anything uncertain is left for the reception instead of failing the whole import.
    /// </summary>
    public async Task<XdSyncResult> SyncAllXdCustomersAsync(
        ClinicContext context,
        CancellationToken ct,
        string? planToken = null
    )
    {
        if (!xd.Capabilities.CustomerRead)
            return planToken is null ? new XdSyncResult(0, 0, 0) : throw new XdNotConfiguredException();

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

            var toAdd = BuildPatientReferencesFromXd(
                context.ClinicId,
                organizationId,
                plan.ToCreate,
                existingKeys,
                clock.GetUtcNow()
            );
            var toLink = plan
                .ToLink.Select(x => Reference(context.ClinicId, x.Patient.PatientId, x.Customer))
                .ToList();
            var canWrite = xd.Capabilities.CustomerWrite;
            IReadOnlyList<XdContactTarget>? targets = null;
            if (planToken is not null)
            {
                targets = await GetContactTargetsAsync(context, allXd, PlannedLinks(plan, toAdd, toLink), ct);
                var confirmed = SummarizeContactPlan(context, plan, targets, canWrite);
                if (!string.Equals(confirmed.Token, planToken, StringComparison.Ordinal))
                    throw new ConflictException(
                        "O plano de sincronização mudou. Reveja as alterações e confirme novamente.",
                        "XdSyncPlanChanged"
                    );
            }

            await store.AddPatientsBatchAsync(toAdd, context.ActorId, ct);
            await store.LinkCustomersAsync(toLink, context.ActorId, ct);
            var currentTargets = await GetContactTargetsAsync(context, allXd, [], ct);
            // An erasure can suppress an import or link while it is being saved. Only process
            // links that still exist and whose contacts and versions match the confirmed snapshot.
            targets = targets is null ? currentTargets : KeepUnchangedTargets(targets, currentTargets);
            var contacts = await SyncXdContactsAsync(context, targets, canWrite, ct);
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
        var organizationId = await store.GetOrganizationIdAsync(context.ClinicId, ct);
        var toAdd = BuildPatientReferencesFromXd(
            context.ClinicId,
            organizationId,
            plan.ToCreate,
            existingKeys,
            clock.GetUtcNow()
        );
        var toLink = plan
            .ToLink.Select(x => Reference(context.ClinicId, x.Patient.PatientId, x.Customer))
            .ToList();
        var targets = await GetContactTargetsAsync(context, allXd, PlannedLinks(plan, toAdd, toLink), ct);
        var canWrite = xd.Capabilities.CustomerWrite;
        var contacts = SummarizeContactPlan(context, plan, targets, canWrite);
        var appOnly = await store.PatientsNotInXdAsync(context.ClinicId, xd.ConnectionId, 1, 1, ct);
        return new(
            plan.ToCreate.Count,
            plan.ToLink.Count,
            plan.NeedsReview,
            plan.AlreadyLinked,
            allXd.Count,
            allXd.Count(x => x.Phone is null),
            // Records about to be linked by NIF are not "only in the app".
            Math.Max(0, appOnly.TotalCount - plan.ToLink.Count),
            contacts.Updates,
            contacts.Writes,
            canWrite,
            contacts.Token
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
        List<(XdMatchCandidate Patient, XdCustomer Customer)> ToLink,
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
        var toLink = new List<(XdMatchCandidate Patient, XdCustomer Customer)>();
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
                toLink.Add((match, customer));
            else
                needsReview++;
        }

        return new(toCreate, toLink, needsReview, linkedIds.Count);
    }

    private sealed record XdContactTarget(XdContactLink Link, XdCustomer Customer);

    private static IReadOnlyList<XdContactTarget> KeepUnchangedTargets(
        IReadOnlyList<XdContactTarget> confirmed,
        IReadOnlyList<XdContactTarget> current
    )
    {
        var links = current.ToDictionary(x => x.Link.ReferenceId, x => x.Link);
        return confirmed
            .Where(target =>
            {
                var link = target.Link;
                return links.TryGetValue(link.ReferenceId, out var persisted)
                    && link.Phone == persisted.Phone
                    && link.Email == persisted.Email
                    && link.States.OrderBy(x => x.Field)
                        .Select(x => (x.Id, x.Version))
                        .SequenceEqual(persisted.States.OrderBy(x => x.Field).Select(x => (x.Id, x.Version)));
            })
            .ToList();
    }

    private static IEnumerable<XdContactLink> PlannedLinks(
        XdImportPlan plan,
        IReadOnlyList<(Patient Patient, ExternalCustomerReference Reference)> toAdd,
        IReadOnlyList<ExternalCustomerReference> toLink
    ) =>
        toAdd
            .Select(x => ToContactLink(x.Reference, x.Patient.Phone, x.Patient.Email))
            .Concat(
                toLink.Select(
                    (reference, i) =>
                        ToContactLink(reference, plan.ToLink[i].Patient.Phone, plan.ToLink[i].Patient.Email)
                )
            );

    private static XdContactLink ToContactLink(
        ExternalCustomerReference reference,
        string? phone,
        string? email
    ) =>
        new(reference.Id, reference.PatientId, reference.CustomerId, reference.CustomerKey, phone, email, []);

    private async Task<IReadOnlyList<XdContactTarget>> GetContactTargetsAsync(
        ClinicContext context,
        IReadOnlyList<XdCustomer> allXd,
        IEnumerable<XdContactLink> plannedLinks,
        CancellationToken ct
    )
    {
        var customers = allXd.ToDictionary(x => x.Id);
        var links = await store.GetXdContactLinksAsync(context.ClinicId, xd.ConnectionId, ct);
        var targets = new List<XdContactTarget>();
        foreach (var link in links.Concat(plannedLinks))
        {
            // A missing or re-used customer tells nothing about this person's contacts.
            if (customers.TryGetValue(link.CustomerId, out var customer) && customer.Key == link.CustomerKey)
                targets.Add(new(link, customer));
        }
        return targets;
    }

    private (int Updates, int Writes, string Token) SummarizeContactPlan(
        ClinicContext context,
        XdImportPlan plan,
        IReadOnlyList<XdContactTarget> targets,
        bool canWrite
    )
    {
        using var hash = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, PlanKey);
        void Add(object value) => hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(value));
        Add(
            new
            {
                context.ClinicId,
                context.ActorId,
                xd.ConnectionId,
                CanWrite = canWrite,
            }
        );
        Add(plan.ToCreate.OrderBy(x => x.Id));
        Add(plan.ToLink.OrderBy(x => x.Customer.Id));
        Add(new { plan.NeedsReview, plan.AlreadyLinked });

        var created = plan.ToCreate.Select(x => x.Id).ToHashSet();
        var (updates, writes) = (0, 0);
        foreach (var (link, customer) in targets.OrderBy(x => x.Customer.Id))
        {
            foreach (var field in ContactFields)
            {
                var (existing, app, fromXd) = ContactValues(link, customer, field);
                var state = existing?.Copy() ?? new XdContactState(context.ClinicId, link.ReferenceId, field);
                var before = state.Fingerprint();
                var action = state.Reconcile(app, fromXd, customer.SyncStamp, canWrite);
                if (action == XdContactAction.TakeFromXd)
                    updates++;
                if (action == XdContactAction.WriteToXd)
                    writes++;
                if (action == XdContactAction.None && before == state.Fingerprint())
                    continue;
                Add(
                    new
                    {
                        Customer = customer.Id,
                        customer.Key,
                        customer.SyncStamp,
                        Patient = created.Contains(customer.Id) ? (Guid?)null : link.PatientId,
                        Field = field,
                        App = app,
                        Xd = fromXd,
                        State = before,
                        Version = existing?.Version,
                        Action = action,
                    }
                );
            }
        }
        return (updates, writes, Convert.ToHexString(hash.GetHashAndReset()));
    }

    private static readonly XdContactField[] ContactFields = [XdContactField.Phone, XdContactField.Email];

    private static (XdContactState? State, string? App, string? Xd) ContactValues(
        XdContactLink link,
        XdCustomer customer,
        XdContactField field
    ) =>
        (
            link.States.FirstOrDefault(x => x.Field == field),
            field == XdContactField.Phone ? link.Phone : link.Email,
            field == XdContactField.Phone ? customer.Phone : customer.Email
        );

    private async Task<(int Updated, int Written, int Issues)> SyncXdContactsAsync(
        ClinicContext context,
        IReadOnlyList<XdContactTarget> targets,
        bool canWrite,
        CancellationToken ct
    )
    {
        var changed = new List<XdContactState>();
        var (updated, written, issues) = (0, 0, 0);
        foreach (var (link, customer) in targets)
        {
            foreach (var field in ContactFields)
            {
                var (existing, app, fromXd) = ContactValues(link, customer, field);
                var state = existing ?? new XdContactState(context.ClinicId, link.ReferenceId, field);
                var before = state.Fingerprint();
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
