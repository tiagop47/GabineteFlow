using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Mappers;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Services;
using Moq;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class XdCustomerImportTests
{
    private static readonly Guid Connection = Guid.NewGuid();
    private readonly Mock<IClinicRepository> store = new();
    private readonly Mock<IXdCustomerLinkRepository> xdLinks = new();
    private readonly Mock<IXdIntegrationService> xd = new();
    private readonly ClinicContext context = new(Guid.NewGuid(), "actor");
    private readonly List<(Patient patient, ExternalCustomerReference reference)> created = [];
    private readonly List<ExternalCustomerReference> linked = [];
    private readonly HashSet<int> erased = [];
    private readonly List<XdContactLink> links = [];
    private readonly ClinicApplication service;
    private readonly Dictionary<Guid, Patient> patients = [];
    private readonly Dictionary<(int Customer, XdContactField Field), string> externalContacts = [];
    private readonly HashSet<(Guid Patient, XdContactField Field)> auditedWrites = [];

    public XdCustomerImportTests()
    {
        xd.SetupGet(x => x.ConnectionId).Returns(Connection);
        xd.SetupGet(x => x.Capabilities).Returns(new XdCapabilities(true, true));
        store
            .Setup(x => x.GetOrganizationIdAsync(context.ClinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Guid.NewGuid());
        xdLinks
            .Setup(x =>
                x.TryAcquireXdSyncLeaseAsync(
                    It.IsAny<Guid>(),
                    Connection,
                    It.IsAny<string>(),
                    It.IsAny<TimeSpan>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(true);
        xdLinks
            .Setup(x =>
                x.ReleaseXdSyncLeaseAsync(
                    It.IsAny<Guid>(),
                    Connection,
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(Task.CompletedTask);
        xdLinks
            .Setup(x =>
                x.GetLinkedCustomerIdsAsync(context.ClinicId, Connection, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(new HashSet<int>());
        xdLinks
            .Setup(x =>
                x.GetLinkedCustomerKeysAsync(context.ClinicId, Connection, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(new HashSet<string>());
        xdLinks
            .Setup(x =>
                x.GetErasedCustomerIdsAsync(context.ClinicId, Connection, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(() => erased);
        xdLinks
            .Setup(x => x.GetXdContactLinksAsync(context.ClinicId, Connection, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => links);
        xdLinks
            .Setup(x => x.XdContactIssuesAsync(context.ClinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        xdLinks
            .Setup(x =>
                x.ApplyXdContactAsync(
                    context,
                    It.IsAny<Guid>(),
                    It.IsAny<XdContactField>(),
                    It.IsAny<string?>(),
                    It.IsAny<string>(),
                    It.IsAny<XdContactState>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                (
                    ClinicContext _,
                    Guid patientId,
                    XdContactField field,
                    string? _,
                    string value,
                    XdContactState _,
                    CancellationToken _
                ) =>
                {
                    patients[patientId].ApplyXdContact(field, value);
                    return true;
                }
            );
        xdLinks
            .Setup(x =>
                x.AuditXdContactWriteAsync(
                    context,
                    It.IsAny<Guid>(),
                    It.IsAny<XdContactField>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<ClinicContext, Guid, XdContactField, CancellationToken>(
                (_, patientId, field, _) => auditedWrites.Add((patientId, field))
            )
            .Returns(Task.CompletedTask);
        xdLinks
            .Setup(x =>
                x.AddPatientsBatchAsync(
                    It.IsAny<IReadOnlyList<(Patient, ExternalCustomerReference)>>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<IReadOnlyList<(Patient, ExternalCustomerReference)>, string, CancellationToken>(
                (items, _, _) => created.AddRange(items)
            )
            .Returns(Task.CompletedTask);
        xdLinks
            .Setup(x =>
                x.LinkCustomersAsync(
                    It.IsAny<IReadOnlyCollection<ExternalCustomerReference>>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<IReadOnlyCollection<ExternalCustomerReference>, string, CancellationToken>(
                (references, _, _) => linked.AddRange(references)
            )
            .Returns(Task.CompletedTask);
        service = new ClinicApplication(
            store.Object,
            store.Object,
            store.Object,
            store.Object,
            xdLinks.Object,
            xd.Object,
            TimeProvider.System,
            modules: null,
            new AppointmentApplication(store.Object, TimeProvider.System),
            new CashRegisterApplicationService(
                store.Object,
                store.Object,
                store.Object,
                xd.Object,
                TimeProvider.System
            ),
            new ClinicalRecordsApplicationService(
                store.Object,
                store.Object,
                store.Object,
                TimeProvider.System
            ),
            new XdCustomerSyncApplicationService(
                store.Object,
                xdLinks.Object,
                xd.Object,
                TimeProvider.System
            ),
            new ClinicCatalogApplicationService(store.Object)
        );
    }

    private static XdCustomer Customer(int id, string? tax = null, string? phone = null)
    {
        return new XdCustomer(id, $"K{id}", $"Cliente {id}", tax, null, phone, false);
    }

    private async Task<XdSyncResult> Import(XdMatchCandidate[] local, params XdCustomer[] customers)
    {
        xd.Setup(x => x.GetAllCustomersAsync(It.IsAny<CancellationToken>())).ReturnsAsync(customers);
        xdLinks
            .Setup(x => x.GetXdMatchCandidatesAsync(context.ClinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(local);
        return await service.SyncAllXdCustomersAsync(context, CancellationToken.None);
    }

    [Fact]
    public async Task Patient_search_returns_local_patients_when_xd_is_unavailable_without_importing()
    {
        xd.Setup(x =>
                x.SearchCustomersAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>())
            )
            .ThrowsAsync(new TimeoutException());
        var query = "Maria";
        var local = new Patient(context.ClinicId, "Maria", DateTimeOffset.UtcNow).ToDto();
        store
            .Setup(x => x.PatientsPageAsync(context.ClinicId, query, 1, 10, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PagedResult<PatientView>([local], 1, 10, 1));
        store
            .Setup(x => x.SearchPatientsAsync(context.ClinicId, query, 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync([local]);

        var page = await service.PatientsPageAsync(context.ClinicId, query, 1, 10, CancellationToken.None);
        var matches = await service.SearchPatientsAsync(context.ClinicId, query, 1, CancellationToken.None);

        Assert.Equal(local, Assert.Single(page.Items));
        Assert.Equal(1, page.TotalCount);
        Assert.Equal(local, Assert.Single(matches));
        NoWrites();
        xdLinks.Verify(
            x =>
                x.AddPatientsBatchAsync(
                    It.IsAny<IReadOnlyList<(Patient, ExternalCustomerReference)>>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    private XdContactLink Linked(string? phone, string? syncedPhone, int customer = 1)
    {
        var reference = Guid.NewGuid();
        var state = new XdContactState(context.ClinicId, reference, XdContactField.Phone);
        if (syncedPhone is not null)
        {
            state.Reconcile(syncedPhone, syncedPhone, "s0", false);
        }

        var patient = new Patient(context.ClinicId, "Cliente sintético", DateTimeOffset.UtcNow, phone: phone);
        patients[patient.Id] = patient;
        if (syncedPhone is not null)
        {
            externalContacts[(customer, XdContactField.Phone)] = syncedPhone;
        }

        var link = new XdContactLink(reference, patient.Id, customer, $"K{customer}", phone, null, [state]);
        links.Add(link);
        return link;
    }

    private void WritingOn()
    {
        xd.SetupGet(x => x.Capabilities).Returns(new XdCapabilities(true, true, true));
    }

    private void WriteWill(XdContactWriteOutcome outcome)
    {
        xd.Setup(x =>
                x.WriteCustomerContactAsync(
                    It.IsAny<int>(),
                    It.IsAny<string>(),
                    It.IsAny<XdContactField>(),
                    It.IsAny<string?>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                (
                    int customer,
                    string key,
                    XdContactField field,
                    string? expected,
                    string value,
                    CancellationToken _
                ) =>
                {
                    if (
                        outcome == XdContactWriteOutcome.Written
                        && (
                            key != $"K{customer}"
                            || externalContacts.GetValueOrDefault((customer, field)) != expected
                        )
                    )
                    {
                        return new XdContactWriteResult(XdContactWriteOutcome.Changed);
                    }

                    if (outcome == XdContactWriteOutcome.Written)
                    {
                        externalContacts[(customer, field)] = value;
                    }

                    return new XdContactWriteResult(outcome, "s9");
                }
            );
    }

    private void NoWrites()
    {
        xd.Verify(
            x =>
                x.WriteCustomerContactAsync(
                    It.IsAny<int>(),
                    It.IsAny<string>(),
                    It.IsAny<XdContactField>(),
                    It.IsAny<string?>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task A_number_changed_in_the_xd_reaches_the_linked_record()
    {
        var link = Linked("912000001", "912000001");

        var result = await Import([], Customer(1, phone: "912000002"));

        Assert.Equal("912000002", patients[link.PatientId].Phone);
        Assert.Equal(1, result.ContactsUpdated);
        NoWrites();
    }

    [Fact]
    public async Task With_writing_off_a_change_in_the_app_stays_in_the_app()
    {
        Linked("912000002", "912000001");

        await Import([], Customer(1, phone: "912000001"));

        NoWrites();
    }

    [Fact]
    public async Task With_writing_on_a_change_in_the_app_is_written_only_if_the_xd_still_holds_the_old_value()
    {
        WritingOn();
        WriteWill(XdContactWriteOutcome.Written);
        var link = Linked("912000002", "912000001");

        var result = await Import([], Customer(1, phone: "912000001"));

        Assert.Equal("912000002", externalContacts[(1, XdContactField.Phone)]);
        Assert.Equal(1, result.ContactsWritten);
        Assert.Contains((link.PatientId, XdContactField.Phone), auditedWrites);
        Assert.Equal("s9", link.States[0].WrittenStamp);
    }

    [Fact]
    public async Task The_intention_is_saved_before_calling_the_xd()
    {
        WritingOn();
        var link = Linked("912000002", "912000001");
        var savedBeforeCall = false;
        xdLinks
            .Setup(x =>
                x.SaveXdContactStatesAsync(
                    It.IsAny<IReadOnlyCollection<XdContactState>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<IReadOnlyCollection<XdContactState>, CancellationToken>(
                (states, _) => savedBeforeCall |= states.Any(x => x.WrittenValue == "912000002")
            )
            .Returns(Task.CompletedTask);
        xd.Setup(x =>
                x.WriteCustomerContactAsync(
                    It.IsAny<int>(),
                    It.IsAny<string>(),
                    It.IsAny<XdContactField>(),
                    It.IsAny<string?>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(() => Assert.True(savedBeforeCall))
            .ReturnsAsync(new XdContactWriteResult(XdContactWriteOutcome.Written, "s9"));

        await Import([], Customer(1, phone: "912000001"));

        Assert.True(savedBeforeCall);
        Assert.Equal("912000002", link.States[0].WrittenValue);
    }

    [Fact]
    public async Task An_unavailable_xd_keeps_the_pending_write_and_stops_trying_until_the_next_pass()
    {
        WritingOn();
        var unknownWrites = new Dictionary<int, string>();
        xd.Setup(x =>
                x.WriteCustomerContactAsync(
                    It.IsAny<int>(),
                    It.IsAny<string>(),
                    It.IsAny<XdContactField>(),
                    It.IsAny<string?>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(
                (int customer, string _, XdContactField _, string? _, string value, CancellationToken _) =>
                {
                    if (!unknownWrites.TryAdd(customer, value))
                    {
                        throw new InvalidOperationException("Repeated write with an unknown outcome.");
                    }

                    throw new XdUnavailableException();
                }
            );
        var first = Linked("912000002", "912000001", 1);
        Linked("912000004", "912000003", 2);

        var result = await Import([], Customer(1, phone: "912000001"), Customer(2, phone: "912000003"));

        Assert.Equal("912000002", first.States[0].WrittenValue);
        Assert.Equal(0, result.ContactsWritten);
        Assert.Equal("912000002", unknownWrites[1]);
        xd.Verify(
            x =>
                x.WriteCustomerContactAsync(
                    2,
                    It.IsAny<string>(),
                    It.IsAny<XdContactField>(),
                    It.IsAny<string?>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task A_landline_in_the_xd_mobile_field_is_reported_not_overwritten()
    {
        WritingOn();
        WriteWill(XdContactWriteOutcome.NotWritable);
        var link = Linked("912000002", "912000001");

        await Import([], Customer(1, phone: "912000001"));

        Assert.Equal(XdContactIssue.NotWritable, link.States[0].Issue);
    }

    [Fact]
    public async Task A_customer_that_no_longer_matches_the_link_is_left_alone()
    {
        WritingOn();
        var link = Linked("912000002", "912000001");

        await Import([], new XdCustomer(1, "OUTRA", "Outra pessoa", null, null, "912000009", false));

        NoWrites();
        Assert.Equal("912000001", link.States[0].Synced);
        xdLinks.Verify(
            x =>
                x.ApplyXdContactAsync(
                    It.IsAny<ClinicContext>(),
                    It.IsAny<Guid>(),
                    It.IsAny<XdContactField>(),
                    It.IsAny<string?>(),
                    It.IsAny<string>(),
                    It.IsAny<XdContactState>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task Customers_without_a_mobile_are_counted_for_reception()
    {
        var result = await Import([], Customer(1, phone: "912000001"), Customer(2));
        Assert.Equal(1, result.WithoutMobile);
    }

    [Fact]
    public async Task The_preview_says_what_would_happen_without_writing()
    {
        xd.Setup(x => x.GetAllCustomersAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([Customer(1), Customer(2, "123456789")]);
        var patient = Guid.NewGuid();
        xdLinks
            .Setup(x => x.GetXdMatchCandidatesAsync(context.ClinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([new XdMatchCandidate(patient, "123456789", null, true, false)]);
        xdLinks
            .Setup(x =>
                x.PatientsNotInXdAsync(context.ClinicId, Connection, 1, 1, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(new PagedResult<PatientView>([], 1, 1, 3));

        var preview = await service.PreviewXdSyncAsync(context, CancellationToken.None);

        Assert.Equal(new XdSyncPreview(1, 1, 0, 0, 2, 2, 2, 0, 0, false, preview.PlanToken), preview);
        Assert.Equal(64, preview.PlanToken.Length);
        Assert.Empty(created);
        Assert.Empty(linked);
        xdLinks.Verify(
            x =>
                x.AddPatientsBatchAsync(
                    It.IsAny<IReadOnlyList<(Patient, ExternalCustomerReference)>>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task The_preview_counts_contacts_in_both_directions_without_writing()
    {
        WritingOn();
        var link = Linked("912000002", "912000001");
        links[0] = link with { Email = null };
        xd.Setup(x => x.GetAllCustomersAsync(default))
            .ReturnsAsync([Customer(1, phone: "912000001") with { Email = "teste@example.test" }]);
        xdLinks.Setup(x => x.GetXdMatchCandidatesAsync(context.ClinicId, default)).ReturnsAsync([]);
        xdLinks
            .Setup(x => x.PatientsNotInXdAsync(context.ClinicId, Connection, 1, 1, default))
            .ReturnsAsync(new PagedResult<PatientView>([], 1, 1, 0));
        var stateBefore = link.States[0].Fingerprint();

        var preview = await service.PreviewXdSyncAsync(context, default);
        Assert.Equal(1, preview.ContactsToUpdate);
        Assert.Equal(1, preview.ContactsToWrite);
        Assert.Equal(stateBefore, link.States[0].Fingerprint());
        NoWrites();
        Assert.Empty(created);
        Assert.Empty(linked);
    }

    [Fact]
    public async Task Changing_a_planned_contact_requires_fresh_confirmation_even_with_the_same_counts()
    {
        WritingOn();
        WriteWill(XdContactWriteOutcome.Written);
        var link = Linked("912000002", "912000001");
        xd.Setup(x => x.GetAllCustomersAsync(default)).ReturnsAsync([Customer(1, phone: "912000001")]);
        xdLinks.Setup(x => x.GetXdMatchCandidatesAsync(context.ClinicId, default)).ReturnsAsync([]);
        xdLinks
            .Setup(x => x.PatientsNotInXdAsync(context.ClinicId, Connection, 1, 1, default))
            .ReturnsAsync(new PagedResult<PatientView>([], 1, 1, 0));

        var original = await service.PreviewXdSyncAsync(context, default);
        links[0] = link with { Phone = "912000003" };
        var error = await Assert.ThrowsAsync<ConflictException>(() =>
            service.SyncAllXdCustomersAsync(context, default, original.PlanToken)
        );
        Assert.Equal("XdSyncPlanChanged", error.Code);
        NoWrites();
        xdLinks.Verify(
            x =>
                x.SaveXdContactStatesAsync(
                    It.IsAny<IReadOnlyCollection<XdContactState>>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
        Assert.Empty(created);
        Assert.Empty(linked);

        var current = await service.PreviewXdSyncAsync(context, default);
        Assert.Equal(original.ContactsToWrite, current.ContactsToWrite);
        Assert.NotEqual(original.PlanToken, current.PlanToken);
        var result = await service.SyncAllXdCustomersAsync(context, default, current.PlanToken);
        Assert.Equal(1, result.ContactsWritten);
        Assert.Equal("912000003", externalContacts[(1, XdContactField.Phone)]);
    }

    [Fact]
    public async Task An_anonymized_customer_is_not_recreated_nor_linked_by_nif()
    {
        erased.UnionWith([1, 2]);

        var result = await Import(
            [new XdMatchCandidate(Guid.NewGuid(), "123456789", null, true, false)],
            Customer(1),
            Customer(2, "123456789"),
            Customer(3)
        );

        Assert.Equal(3, Assert.Single(created).reference.CustomerId);
        Assert.Empty(linked);
        Assert.Equal((1, 0, 0), (result.Imported, result.Linked, result.NeedsReview));
    }

    [Fact]
    public async Task An_anonymized_customer_cannot_be_imported_or_linked_by_hand()
    {
        erased.Add(1);
        xd.Setup(x => x.GetCustomerAsync(1, It.IsAny<CancellationToken>())).ReturnsAsync(Customer(1));
        var patient = new Patient(Guid.NewGuid(), "Local", DateTimeOffset.UtcNow);
        store
            .Setup(x => x.GetPatientAsync(context.ClinicId, patient.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(patient);

        await Assert.ThrowsAsync<ConflictException>(() =>
            service.ImportPatientAsync(context, 1, CancellationToken.None)
        );
        await Assert.ThrowsAsync<ConflictException>(() =>
            service.LinkPatientAsync(context, patient.Id, 1, CancellationToken.None)
        );
    }

    [Fact]
    public async Task A_matching_nif_links_the_existing_patient_instead_of_failing_or_duplicating()
    {
        var existing = new XdMatchCandidate(Guid.NewGuid(), "123456789", null, true, false);

        var result = await Import([existing], Customer(1, "123 456 789"), Customer(2, "987654321"));

        Assert.Equal(existing.PatientId, Assert.Single(linked).PatientId);
        Assert.Equal("987654321", Assert.Single(created).patient.TaxNumber);
        Assert.Equal((1, 1, 0), (result.Imported, result.Linked, result.NeedsReview));
    }

    [Fact]
    public async Task A_nif_already_linked_or_inactive_or_repeated_in_the_xd_is_left_for_review()
    {
        var linkedOne = new XdMatchCandidate(Guid.NewGuid(), "111111111", null, true, true);
        var inactive = new XdMatchCandidate(Guid.NewGuid(), "222222222", null, false, false);

        var result = await Import(
            [linkedOne, inactive],
            Customer(1, "111111111"),
            Customer(2, "222222222"),
            Customer(3, "333333333"),
            Customer(4, "333333333")
        );

        Assert.Empty(linked);
        Assert.Single(created);
        Assert.Equal(3, result.NeedsReview);
    }

    [Fact]
    public async Task Without_a_nif_the_same_phone_only_asks_for_review_and_never_merges()
    {
        var local = new XdMatchCandidate(Guid.NewGuid(), null, "+351 912 000 001", true, false);

        var result = await Import([local], Customer(1, phone: "912000001"), Customer(2, phone: "912000002"));

        Assert.Empty(linked);
        Assert.Equal("912000002", Assert.Single(created).patient.Phone);
        Assert.Equal(1, result.NeedsReview);
    }

    [Fact]
    public async Task Repeating_the_import_with_everything_linked_writes_nothing()
    {
        xdLinks
            .Setup(x =>
                x.GetLinkedCustomerIdsAsync(context.ClinicId, Connection, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(new HashSet<int> { 1 });

        var result = await Import([], Customer(1, "123456789"));

        Assert.Empty(created);
        Assert.Empty(linked);
        Assert.Equal((0, 0), (result.Imported, result.Linked));
    }

    [Fact]
    public async Task Without_xd_the_import_does_nothing()
    {
        xd.SetupGet(x => x.Capabilities).Returns(new XdCapabilities(false, false));

        var result = await service.SyncAllXdCustomersAsync(context, CancellationToken.None);

        Assert.Equal(0, result.Imported);
        Assert.Empty(created);
        Assert.Empty(linked);
        NoWrites();
    }

    [Fact]
    public async Task Colliding_or_already_linked_xd_keys_are_skipped_for_review_instead_of_fabricating_keys()
    {
        xdLinks
            .Setup(x =>
                x.GetLinkedCustomerKeysAsync(context.ClinicId, Connection, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "EXISTING-KEY" });

        var result = await Import(
            [],
            new XdCustomer(10, "DUP-KEY", "Cliente A", null, null, null, false),
            new XdCustomer(11, "dup-key", "Cliente B", null, null, null, false),
            new XdCustomer(12, "existing-key", "Cliente C", null, null, null, false),
            new XdCustomer(13, "   ", "Cliente Sem Chave", null, null, null, false),
            new XdCustomer(14, "UNIQUE-KEY", "Cliente Válido", null, null, null, false)
        );

        var imported = Assert.Single(created);
        Assert.Equal(14, imported.reference.CustomerId);
        Assert.Equal("UNIQUE-KEY", imported.reference.CustomerKey);
        Assert.Empty(linked);
        Assert.Equal((1, 0, 4), (result.Imported, result.Linked, result.NeedsReview));
    }

    [Fact]
    public async Task Duplicate_xd_customer_ids_in_snapshot_do_not_crash_and_are_skipped_for_review()
    {
        var result = await Import(
            [],
            new XdCustomer(20, "K20", "Cliente Duplicado 1", null, null, null, false),
            new XdCustomer(20, "K20", "Cliente Duplicado 2", null, null, null, false),
            new XdCustomer(21, "K21", "Cliente Único", null, null, null, false)
        );

        Assert.Equal(21, Assert.Single(created).reference.CustomerId);
        Assert.Equal((1, 0, 1), (result.Imported, result.Linked, result.NeedsReview));
    }

    [Fact]
    public async Task Manual_import_and_link_reject_already_linked_customer_id_or_key_with_conflict()
    {
        xdLinks
            .Setup(x =>
                x.GetLinkedCustomerIdsAsync(context.ClinicId, Connection, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(new HashSet<int> { 50 });
        xdLinks
            .Setup(x =>
                x.GetLinkedCustomerKeysAsync(context.ClinicId, Connection, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "CLI-50" });

        xd.Setup(x => x.GetCustomerAsync(50, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new XdCustomer(50, "CLI-50", "Cliente Já Ligado", null, null, null, false));
        xd.Setup(x => x.GetCustomerAsync(51, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new XdCustomer(51, "cli-50", "Cliente Chave Colidente", null, null, null, false));

        var otherPatient = new Patient(Guid.NewGuid(), "Outra Ficha", DateTimeOffset.UtcNow);
        store
            .Setup(x => x.GetPatientAsync(context.ClinicId, otherPatient.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(otherPatient);

        await Assert.ThrowsAsync<ConflictException>(() =>
            service.ImportPatientAsync(context, 50, CancellationToken.None)
        );
        await Assert.ThrowsAsync<ConflictException>(() =>
            service.ImportPatientAsync(context, 51, CancellationToken.None)
        );
        await Assert.ThrowsAsync<ConflictException>(() =>
            service.LinkPatientAsync(context, otherPatient.Id, 50, CancellationToken.None)
        );
        await Assert.ThrowsAsync<ConflictException>(() =>
            service.LinkPatientAsync(context, otherPatient.Id, 51, CancellationToken.None)
        );
        store.Verify(
            x =>
                x.AddPatientAsync(
                    It.IsAny<Patient>(),
                    It.IsAny<ExternalCustomerReference?>(),
                    It.IsAny<ClinicContext>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
        xdLinks.Verify(
            x =>
                x.LinkCustomerAsync(
                    It.IsAny<ExternalCustomerReference>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task Manual_link_is_idempotent_for_the_same_patient_and_xd_reference_ignoring_key_case()
    {
        var patient = new Patient(Guid.NewGuid(), "Ficha Existente", DateTimeOffset.UtcNow);
        var existingRef = new ExternalCustomerReference(
            context.ClinicId,
            patient.Id,
            Connection,
            60,
            "CLI-60",
            DateTimeOffset.UtcNow
        );
        store
            .Setup(x => x.GetPatientAsync(context.ClinicId, patient.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(patient);
        store
            .Setup(x => x.GetReferenceAsync(context.ClinicId, patient.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(existingRef);
        xd.Setup(x => x.GetCustomerAsync(60, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new XdCustomer(60, "cli-60", "Cliente 60", null, null, null, false));
        xd.Setup(x => x.GetCustomerAsync(61, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new XdCustomer(61, "CLI-61", "Outro Cliente", null, null, null, false));

        await service.LinkPatientAsync(context, patient.Id, 60, CancellationToken.None);

        await Assert.ThrowsAsync<ConflictException>(() =>
            service.LinkPatientAsync(context, patient.Id, 61, CancellationToken.None)
        );
        xdLinks.Verify(
            x =>
                x.LinkCustomerAsync(
                    It.IsAny<ExternalCustomerReference>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }
}
