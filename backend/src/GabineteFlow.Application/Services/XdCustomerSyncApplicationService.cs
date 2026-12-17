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
    IXdCustomerLinkRepository xdLinks,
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
            !await xdLinks.TryAcquireXdSyncLeaseAsync(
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
                await xdLinks.GetLinkedCustomerKeysAsync(context.ClinicId, xd.ConnectionId, ct)
            ).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var plan = await PlanXdImportAsync(context.ClinicId, allXd, existingKeys, ct);

            var toAdd = BuildPatientReferencesFromXd(
                context.ClinicId,
                organizationId,
                plan.ToCreate,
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

            await xdLinks.AddPatientsBatchAsync(toAdd, context.ActorId, ct);
            await xdLinks.LinkCustomersAsync(toLink, context.ActorId, ct);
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
            await xdLinks.ReleaseXdSyncLeaseAsync(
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
            await xdLinks.GetLinkedCustomerKeysAsync(context.ClinicId, xd.ConnectionId, ct)
        ).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var plan = await PlanXdImportAsync(context.ClinicId, allXd, existingKeys, ct);
        var organizationId = await store.GetOrganizationIdAsync(context.ClinicId, ct);
        var toAdd = BuildPatientReferencesFromXd(
            context.ClinicId,
            organizationId,
            plan.ToCreate,
            clock.GetUtcNow()
        );
        var toLink = plan
            .ToLink.Select(x => Reference(context.ClinicId, x.Patient.PatientId, x.Customer))
            .ToList();
        var targets = await GetContactTargetsAsync(context, allXd, PlannedLinks(plan, toAdd, toLink), ct);
        var canWrite = xd.Capabilities.CustomerWrite;
        var contacts = SummarizeContactPlan(context, plan, targets, canWrite);
        var appOnly = await xdLinks.PatientsNotInXdAsync(context.ClinicId, xd.ConnectionId, 1, 1, ct);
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
        return xdLinks.PatientsNotInXdAsync(context.ClinicId, xd.ConnectionId, page, pageSize, ct);
    }

    public Task<IReadOnlyList<XdContactIssueView>> XdContactIssuesAsync(Guid clinic, CancellationToken ct) =>
        xdLinks.XdContactIssuesAsync(clinic, ct);

    public Task ResolveXdContactIssueAsync(
        ClinicContext context,
        Guid id,
        bool useXd,
        CancellationToken ct
    ) => xdLinks.ResolveXdContactIssueAsync(context, id, useXd, null, ct);

    public Task ResolveXdContactIssueAsync(
        ClinicContext context,
        Guid id,
        bool useXd,
        int? version,
        CancellationToken ct
    ) => xdLinks.ResolveXdContactIssueAsync(context, id, useXd, version, ct);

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

    private sealed record XdCustomerCollisions(HashSet<int> DuplicateIds, HashSet<string> DuplicateKeys);

    private static string? NormalizeXdKey(string? key)
    {
        var trimmed = key?.Trim();
        return string.IsNullOrEmpty(trimmed) || trimmed.Length > 50 ? null : trimmed;
    }

    private static XdCustomerCollisions FindCustomerCollisions(IReadOnlyList<XdCustomer> allXd)
    {
        var seenIds = new HashSet<int>();
        var duplicateIds = new HashSet<int>();
        var keyOwner = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var duplicateKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var customer in allXd)
        {
            if (!seenIds.Add(customer.Id))
                duplicateIds.Add(customer.Id);
            var key = NormalizeXdKey(customer.Key);
            if (key is null)
                continue;
            if (keyOwner.TryGetValue(key, out var existingId) && existingId != customer.Id)
                duplicateKeys.Add(key);
            else
                keyOwner[key] = customer.Id;
        }
        return new(duplicateIds, duplicateKeys);
    }

    private async Task<XdImportPlan> PlanXdImportAsync(
        Guid clinic,
        IReadOnlyList<XdCustomer> allXd,
        IReadOnlySet<string> existingKeys,
        CancellationToken ct
    )
    {
        var linkedIds = await xdLinks.GetLinkedCustomerIdsAsync(clinic, xd.ConnectionId, ct);
        var erasedIds = await xdLinks.GetErasedCustomerIdsAsync(clinic, xd.ConnectionId, ct);
        var local = await xdLinks.GetXdMatchCandidatesAsync(clinic, ct);
        var byTax = local
            .Where(x => x.TaxNumber is not null)
            .GroupBy(x => x.TaxNumber!)
            .ToDictionary(g => g.Key, g => g.First());
        var phones = local
            .Where(x => x.Active && !x.Linked)
            .Select(x => PhoneKey(x.Phone))
            .OfType<string>()
            .ToHashSet();

        var collisions = FindCustomerCollisions(allXd);
        var reservedKeys = new HashSet<string>(existingKeys, StringComparer.OrdinalIgnoreCase);
        var reservedPatients = new HashSet<Guid>();
        var seenDuplicateIds = new HashSet<int>();
        var seenTax = new HashSet<string>();
        var toCreate = new List<XdCustomer>();
        var toLink = new List<(XdMatchCandidate Patient, XdCustomer Customer)>();
        var needsReview = 0;

        foreach (var customer in allXd.Where(c => !linkedIds.Contains(c.Id) && !erasedIds.Contains(c.Id)))
        {
            if (collisions.DuplicateIds.Contains(customer.Id))
            {
                if (seenDuplicateIds.Add(customer.Id))
                    needsReview++;
                continue;
            }
            var key = NormalizeXdKey(customer.Key);
            if (key is null || collisions.DuplicateKeys.Contains(key) || reservedKeys.Contains(key))
            {
                needsReview++;
                continue;
            }

            PlanSingleCustomer(
                customer,
                key,
                byTax,
                phones,
                seenTax,
                reservedKeys,
                reservedPatients,
                toCreate,
                toLink,
                ref needsReview
            );
        }

        return new(toCreate, toLink, needsReview, linkedIds.Count);
    }

    private static void PlanSingleCustomer(
        XdCustomer customer,
        string key,
        Dictionary<string, XdMatchCandidate> byTax,
        HashSet<string> phones,
        HashSet<string> seenTax,
        HashSet<string> reservedKeys,
        HashSet<Guid> reservedPatients,
        List<XdCustomer> toCreate,
        List<(XdMatchCandidate Patient, XdCustomer Customer)> toLink,
        ref int needsReview
    )
    {
        var tax = SafeTaxNumber(customer.TaxNumber);
        if (tax is null)
        {
            if (PhoneKey(customer.Phone) is { } phone && phones.Contains(phone))
                needsReview++;
            else if (reservedKeys.Add(key))
                toCreate.Add(customer);
            else
                needsReview++;
            return;
        }

        if (!seenTax.Add(tax))
        {
            needsReview++;
            return;
        }

        if (!byTax.TryGetValue(tax, out var match))
        {
            if (reservedKeys.Add(key))
                toCreate.Add(customer);
            else
                needsReview++;
            return;
        }

        if (match.Active && !match.Linked && reservedPatients.Add(match.PatientId) && reservedKeys.Add(key))
            toLink.Add((match, customer));
        else
            needsReview++;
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
        var collisions = FindCustomerCollisions(allXd);
        var customers = allXd.Where(x => !collisions.DuplicateIds.Contains(x.Id)).ToDictionary(x => x.Id);
        var links = await xdLinks.GetXdContactLinksAsync(context.ClinicId, xd.ConnectionId, ct);
        var targets = new List<XdContactTarget>();
        foreach (var link in links.Concat(plannedLinks))
        {
            // A missing, duplicated or colliding customer tells nothing reliable about this person's contacts.
            if (
                customers.TryGetValue(link.CustomerId, out var customer)
                && NormalizeXdKey(customer.Key) is { } key
                && !collisions.DuplicateKeys.Contains(key)
                && string.Equals(key, link.CustomerKey, StringComparison.OrdinalIgnoreCase)
            )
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
                        await xdLinks.ApplyXdContactAsync(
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
                    await xdLinks.SaveXdContactStatesAsync([state], ct);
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
                                await xdLinks.AuditXdContactWriteAsync(context, link.PatientId, field, ct);
                                written++;
                                break;
                            case XdContactWriteOutcome.NotWritable:
                                state.WriteNotPossible(fromXd);
                                break;
                            default:
                                state.WriteRefused();
                                break;
                        }
                        await xdLinks.SaveXdContactStatesAsync([state], ct);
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
        await xdLinks.SaveXdContactStatesAsync(changed, ct);
        issues = (await xdLinks.XdContactIssuesAsync(context.ClinicId, ct)).Count;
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
        DateTimeOffset now
    )
    {
        var toAdd = new List<(Patient patient, ExternalCustomerReference reference)>();
        foreach (var c in customers)
        {
            var key = NormalizeXdKey(c.Key);
            if (key is null)
                continue;
            var patient = SafePatientFromXd(organizationId, c, now);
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
        await xdLinks.LinkCustomerAsync(
            Reference(context.ClinicId, patientId, customer),
            context.ActorId,
            ct
        );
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
            throw new ConflictException("Este cliente XD já está associado a uma ficha neste gabinete.");
        var linkedKeys = await xdLinks.GetLinkedCustomerKeysAsync(clinicId, xd.ConnectionId, ct);
        if (
            linkedKeys is not null
            && linkedKeys.Any(x => string.Equals(x, customerKey, StringComparison.OrdinalIgnoreCase))
        )
            throw new ConflictException(
                "Já existe uma ficha associada à mesma chave de cliente XD neste gabinete."
            );
    }

    /// <summary>The XD customer to import as a new patient: it must exist, be active, not erased and not yet linked.</summary>
    public async Task<XdCustomer> UnlinkedCustomerAsync(Guid clinicId, int customerId, CancellationToken ct)
    {
        var customer = await VerifiedCustomer(clinicId, customerId, ct);
        await EnsureXdCustomerNotLinkedAsync(
            clinicId,
            customer.Id,
            Rules.Text(customer.Key, 50, "Chave XD"),
            ct
        );
        return customer;
    }

    private async Task<XdCustomer> VerifiedCustomer(Guid clinicId, int id, CancellationToken ct)
    {
        if (id <= 0)
            throw new DomainException("Identificador XD inválido.");
        var customer = await xd.GetCustomerAsync(id, ct) ?? throw new NotFoundException();
        if (customer.Inactive)
            throw new ConflictException("O cliente XD está inativo.");
        var erased = await xdLinks.GetErasedCustomerIdsAsync(clinicId, xd.ConnectionId, ct);
        if (erased.Contains(id))
            throw new ConflictException(
                "Os dados deste cliente XD foram anonimizados a pedido do titular e não podem ser importados."
            );
        return customer;
    }

    private ExternalCustomerReference Reference(Guid clinic, Guid patient, XdCustomer customer) =>
        new(clinic, patient, xd.ConnectionId, customer.Id, customer.Key, clock.GetUtcNow());

    private static void PageQuery(string? query, int page, int pageSize)
    {
        if (query?.Length > 100 || page is < 1 or > 10000 || pageSize is < 1 or > 100)
            throw new DomainException("Pesquisa ou paginação inválida.");
    }
}
