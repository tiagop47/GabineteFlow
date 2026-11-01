using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Entities;
using Moq;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class XdCustomerImportTests
{
    private static readonly Guid Connection = Guid.NewGuid();
    private readonly Mock<IClinicRepository> store = new();
    private readonly Mock<IXdIntegrationService> xd = new();
    private readonly ClinicContext context = new(Guid.NewGuid(), "actor");
    private readonly List<(Patient patient, ExternalCustomerReference reference)> created = [];
    private readonly List<ExternalCustomerReference> linked = [];
    private readonly ClinicApplication service;

    public XdCustomerImportTests()
    {
        xd.SetupGet(x => x.ConnectionId).Returns(Connection);
        xd.SetupGet(x => x.Capabilities).Returns(new XdCapabilities(true, true));
        store
            .Setup(x => x.GetOrganizationIdAsync(context.ClinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Guid.NewGuid());
        store
            .Setup(x =>
                x.GetLinkedCustomerIdsAsync(context.ClinicId, Connection, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(new HashSet<int>());
        store
            .Setup(x =>
                x.GetLinkedCustomerKeysAsync(context.ClinicId, Connection, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(new HashSet<string>());
        store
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
        store
            .Setup(x =>
                x.LinkCustomerAsync(
                    It.IsAny<ExternalCustomerReference>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<ExternalCustomerReference, string, CancellationToken>((r, _, _) => linked.Add(r))
            .Returns(Task.CompletedTask);
        service = new(store.Object, xd.Object, TimeProvider.System);
    }

    private static XdCustomer Customer(int id, string? tax = null, string? phone = null) =>
        new(id, $"K{id}", $"Cliente {id}", tax, null, phone, false);

    private async Task<XdSyncResult> Import(XdMatchCandidate[] local, params XdCustomer[] customers)
    {
        xd.Setup(x => x.GetAllCustomersAsync(It.IsAny<CancellationToken>())).ReturnsAsync(customers);
        store
            .Setup(x => x.GetXdMatchCandidatesAsync(context.ClinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(local);
        return await service.SyncAllXdCustomersAsync(context, CancellationToken.None);
    }

    [Fact]
    public async Task Patient_search_answers_without_contacting_the_xd()
    {
        xd.Setup(x =>
                x.SearchCustomersAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>())
            )
            .ThrowsAsync(new TimeoutException());
        var query = "Maria";
        store
            .Setup(x => x.PatientsPageAsync(context.ClinicId, query, 1, 10, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PagedResult<Patient>([], 1, 10, 0));
        store
            .Setup(x => x.SearchPatientsAsync(context.ClinicId, query, 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        await service.PatientsPageAsync(context.ClinicId, query, 1, 10, CancellationToken.None);
        await service.SearchPatientsAsync(context.ClinicId, query, 1, CancellationToken.None);

        xd.Verify(
            x => x.SearchCustomersAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Never
        );
        store.Verify(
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
        store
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
        xd.Verify(x => x.GetAllCustomersAsync(It.IsAny<CancellationToken>()), Times.Never);
    }
}
