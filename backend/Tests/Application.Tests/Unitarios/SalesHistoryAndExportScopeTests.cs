using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Scheduling.Abstractions;
using Moq;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class SalesHistoryAndExportScopeTests
{
    // Npgsql refuses non-UTC offsets for timestamptz parameters, so a summer day in Lisbon must be
    // queried with UTC bounds that still start and end at local midnight.
    [Theory]
    [InlineData("2026-07-15", "2026-07-14T23:00:00Z", "2026-07-15T23:00:00Z")] // summer time
    [InlineData("2026-03-29", "2026-03-29T00:00:00Z", "2026-03-29T23:00:00Z")] // spring forward (23 h)
    [InlineData("2026-10-25", "2026-10-24T23:00:00Z", "2026-10-26T00:00:00Z")] // fall back (25 h)
    [InlineData("2026-12-10", "2026-12-10T00:00:00Z", "2026-12-11T00:00:00Z")] // winter time
    public async Task Sales_history_of_a_lisbon_day_is_queried_with_utc_bounds_at_local_midnight(
        string day,
        string expectedFrom,
        string expectedTo
    )
    {
        var clinic = Guid.NewGuid();
        var store = new Mock<ISalesRepository>();
        var clinics = new Mock<IClinicRepository>();
        clinics
            .Setup(x => x.GetWorkspaceAsync(clinic, default))
            .ReturnsAsync(new WorkspaceView(clinic, "Sede", "Europe/Lisbon"));
        var nearMidnight = Sale(DateTimeOffset.Parse(expectedFrom).AddMinutes(30));
        store
            .Setup(x =>
                x.ListSalesAsync(
                    clinic,
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                (Guid _, DateTimeOffset from, DateTimeOffset to, CancellationToken _) =>
                    from.Offset == TimeSpan.Zero
                    && to.Offset == TimeSpan.Zero
                    && from == DateTimeOffset.Parse(expectedFrom)
                    && to == DateTimeOffset.Parse(expectedTo)
                        ? [nearMidnight]
                        : []
            );
        var service = new SalesService(store.Object, clinics.Object, TimeProvider.System);

        var listed = await service.ListSalesAsync(clinic, DateOnly.Parse(day), default);

        Assert.Equal(nearMidnight.Id, Assert.Single(listed).Id);
    }

    [Fact]
    public async Task Patient_export_lists_purchases_and_xd_contacts_of_every_authorized_clinic()
    {
        var current = Guid.NewGuid();
        var other = Guid.NewGuid();
        var patient = Guid.NewGuid();
        var context = new ClinicContext(current, "export-test");
        var clinic = new Mock<IClinicApplicationService>();
        clinic
            .Setup(x => x.GetPatientAsync(current, patient, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new PatientView(patient, Guid.NewGuid(), "Cliente Teste", null, null, null, true, default)
            );
        clinic
            .Setup(x =>
                x.PatientAppointmentHistoryAsync(
                    current,
                    patient,
                    It.IsAny<int>(),
                    100,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new PagedResult<PatientAppointmentHistoryItem>([], 1, 100, 0));
        clinic
            .Setup(x => x.AuthorizedHistoryClinicsAsync(current, It.IsAny<CancellationToken>(), false))
            .ReturnsAsync([current, other]);
        var bothClinics = (IReadOnlyCollection<Guid> ids) =>
            ids.Order().SequenceEqual(new[] { current, other }.Order());
        var purchases = new[] { Sale(DateTimeOffset.UtcNow), Sale(DateTimeOffset.UtcNow.AddDays(-1)) };
        var sales = new Mock<ISalesRepository>();
        sales
            .Setup(x =>
                x.ExportPatientSalesAsync(
                    It.Is<IReadOnlyCollection<Guid>>(ids => bothClinics(ids)),
                    patient,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(purchases);
        var contacts = new[] { new XdContactExport(101, "Phone", "912000101", "None", null, null, null) };
        var store = new Mock<IPatientPrivacyRepository>();
        store
            .Setup(x =>
                x.XdContactsAsync(
                    It.Is<IReadOnlyCollection<Guid>>(ids => bothClinics(ids)),
                    patient,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(contacts);
        var privacy = new PatientPrivacyService(
            clinic.Object,
            store.Object,
            new Mock<IPatientContactPreferencesPort>().Object,
            TimeProvider.System,
            new AgendaAccessContext(),
            sales.Object,
            new Mock<ISessionPacksRepository>().Object
        );

        var export = await privacy.ExportAsync(context, patient, default);

        Assert.Equal(purchases.Select(x => x.Id), export.Sales.Select(x => x.Id));
        Assert.Equal(101, Assert.Single(export.XdContacts).XdCustomerId);
    }

    private static SaleView Sale(DateTimeOffset at)
    {
        return new SaleView(Guid.NewGuid(), "V-1", null, null, PaymentMethod.Cash, 10m, at, null, null, []);
    }
}
