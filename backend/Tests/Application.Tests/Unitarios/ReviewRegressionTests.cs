using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using Moq;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class ReviewRegressionTests
{
    private readonly Guid clinic = Guid.NewGuid();
    private readonly Mock<IClinicRepository> store = new(MockBehavior.Strict);
    private readonly Mock<IXdIntegrationService> xd = new(MockBehavior.Strict);

    private ClinicApplication Service(DateTimeOffset now) => new(store.Object, xd.Object, new Clock(now));

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Theory]
    [InlineData(PaymentMethod.Card)]
    [InlineData(PaymentMethod.MbWay)]
    [InlineData(PaymentMethod.BankTransfer)]
    [InlineData(PaymentMethod.Other)]
    public async Task Non_cash_movements_do_not_change_the_physical_drawer(PaymentMethod method)
    {
        var now = DateTimeOffset.Parse("2026-10-22T12:00:00Z");
        SetupWorkspace();
        CashMovementView Movement(CashMovementType type, PaymentMethod payment, decimal amount) =>
            new(Guid.NewGuid(), null, null, null, type, payment, amount, "Review", now, "review");
        store
            .Setup(x =>
                x.ListCashMovementsAsync(
                    clinic,
                    new DateOnly(2026, 10, 22),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<DateTimeOffset>(),
                    default
                )
            )
            .ReturnsAsync(
                new[]
                {
                    Movement(CashMovementType.Float, PaymentMethod.Cash, 100m),
                    Movement(CashMovementType.Income, PaymentMethod.Cash, 50m),
                    Movement(CashMovementType.Expense, PaymentMethod.Cash, 10m),
                    Movement(CashMovementType.Withdrawal, PaymentMethod.Cash, 20m),
                    Movement(CashMovementType.Float, method, 70m),
                    Movement(CashMovementType.Income, method, 90m),
                    Movement(CashMovementType.Expense, method, 25m),
                    Movement(CashMovementType.Withdrawal, method, 5m),
                }
            );
        var summary = await Service(now).GetDailyCashRegisterAsync(clinic, "2026-10-22", default);
        Assert.Equal(120m, summary.ExpectedCashDrawer);
        Assert.Equal(35m, summary.TotalExpense);
        Assert.Equal(140m, summary.TotalIncome);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cash_reconciliation_compares_only_XD_income_when_the_scope_is_verified(bool verified)
    {
        var now = DateTimeOffset.Parse("2026-10-22T12:00:00Z");
        var day = new DateOnly(2026, 10, 22);
        SetupWorkspace();
        CashMovementView Income(decimal amount, FiscalChannel channel) =>
            new(
                Guid.NewGuid(),
                null,
                null,
                null,
                CashMovementType.Income,
                PaymentMethod.Card,
                amount,
                "Pagamento sintético",
                now,
                "test",
                FiscalChannel: channel
            );
        store
            .Setup(x =>
                x.ListCashMovementsAsync(
                    clinic,
                    day,
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<DateTimeOffset>(),
                    default
                )
            )
            .ReturnsAsync([
                Income(30m, FiscalChannel.Xd),
                Income(40m, FiscalChannel.Moloni),
                Income(50m, FiscalChannel.Externo),
                Income(60m, FiscalChannel.SemDocumento),
            ]);
        xd.SetupGet(x => x.HasVerifiedReconciliationScope).Returns(verified);
        if (verified)
        {
            xd.SetupGet(x => x.Capabilities).Returns(new XdCapabilities(true, true, Documents: true));
            xd.Setup(x => x.GetDailyTotalsAsync(day, default)).ReturnsAsync([new("Cartão", 30m)]);
            xd.Setup(x => x.GetDailyTotalsByEmployeeAsync(day, default)).ReturnsAsync([]);
        }

        var result = await Service(now).GetCashReconciliationAsync(clinic, "2026-10-22", default);

        Assert.Equal(180m, result.GabineteSummary.TotalIncome);
        Assert.Equal(verified, result.XdConnected);
        if (verified)
            Assert.Equal(0m, result.Difference);
        else
            Assert.StartsWith("Reconciliação indisponível", Assert.Single(result.Discrepancies));
        xd.Verify(x => x.GetDailyTotalsAsync(day, default), verified ? Times.Once() : Times.Never());
    }

    [Fact]
    public async Task Cash_reconciliation_without_app_invoices_compares_all_income_as_before()
    {
        var now = DateTimeOffset.Parse("2026-10-22T12:00:00Z");
        var day = new DateOnly(2026, 10, 22);
        SetupWorkspace();
        CashMovementView Income(decimal amount, FiscalChannel channel) =>
            new(
                Guid.NewGuid(),
                null,
                null,
                null,
                CashMovementType.Income,
                PaymentMethod.Card,
                amount,
                "Pagamento sintético",
                now,
                "test",
                FiscalChannel: channel
            );
        store
            .Setup(x =>
                x.ListCashMovementsAsync(
                    clinic,
                    day,
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<DateTimeOffset>(),
                    default
                )
            )
            .ReturnsAsync([Income(30m, FiscalChannel.Xd), Income(50m, FiscalChannel.Externo)]);
        // The XD adapter cannot verify its scope, which must not matter without app-issued invoices.
        xd.SetupGet(x => x.HasVerifiedReconciliationScope).Returns(false);
        xd.SetupGet(x => x.Capabilities).Returns(new XdCapabilities(true, true, Documents: true));
        xd.Setup(x => x.GetDailyTotalsAsync(day, default)).ReturnsAsync([new("Cartão", 80m)]);
        xd.Setup(x => x.GetDailyTotalsByEmployeeAsync(day, default)).ReturnsAsync([]);

        var result = await Service(now).GetCashReconciliationAsync(clinic, "2026-10-22", default);

        Assert.True(result.XdConnected);
        Assert.Equal(0m, result.Difference);
        xd.Verify(x => x.GetDailyTotalsAsync(day, default), Times.Once());
    }

    [Theory]
    [InlineData("2026-10-22T23:30:00Z", "Europe/Lisbon", "2026-10-23", "2026-10-22T23:00:00Z")]
    [InlineData("2026-12-22T23:30:00Z", "Europe/Lisbon", "2026-12-22", "2026-12-22T00:00:00Z")]
    [InlineData("2026-10-22T01:30:00Z", "America/New_York", "2026-10-21", "2026-10-21T04:00:00Z")]
    public async Task Default_cash_day_uses_the_clinic_zone_and_reconciliation_uses_the_same_day(
        string instant,
        string zone,
        string expectedDay,
        string expectedStart
    )
    {
        SetupWorkspace(zone);
        var day = DateOnly.ParseExact(expectedDay, "yyyy-MM-dd");
        store
            .Setup(x =>
                x.ListCashMovementsAsync(
                    clinic,
                    day,
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<DateTimeOffset>(),
                    default
                )
            )
            .ReturnsAsync(Array.Empty<CashMovementView>());
        xd.SetupGet(x => x.Capabilities).Returns(new XdCapabilities(true, true, Documents: true));
        xd.SetupGet(x => x.HasVerifiedReconciliationScope).Returns(true);
        xd.Setup(x => x.GetDailyTotalsAsync(day, default)).ReturnsAsync(Array.Empty<XdMethodTotal>());
        xd.Setup(x => x.GetDailyTotalsByEmployeeAsync(day, default))
            .ReturnsAsync(Array.Empty<XdEmployeeDailyTotal>());
        var result = await Service(DateTimeOffset.Parse(instant))
            .GetCashReconciliationAsync(clinic, null, default);
        Assert.Equal(expectedDay, result.Date);
        Assert.Equal(expectedDay, result.GabineteSummary.Date);
        store.Verify(
            x =>
                x.ListCashMovementsAsync(
                    clinic,
                    day,
                    DateTimeOffset.Parse(expectedStart),
                    It.IsAny<DateTimeOffset>(),
                    default
                ),
            Times.Once
        );
        xd.Verify(x => x.GetDailyTotalsAsync(day, default), Times.Once);
        xd.Verify(x => x.GetDailyTotalsByEmployeeAsync(day, default), Times.Once);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-date")]
    [InlineData("2026-02-30")]
    [InlineData("22/10/2026")]
    public async Task Supplied_invalid_cash_date_is_rejected_without_reading_movements(string date)
    {
        SetupWorkspace();
        await Assert.ThrowsAsync<DomainException>(() =>
            Service(DateTimeOffset.UtcNow).GetDailyCashRegisterAsync(clinic, date, default)
        );
        store.Verify(
            x =>
                x.ListCashMovementsAsync(
                    clinic,
                    It.IsAny<DateOnly>(),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<DateTimeOffset>(),
                    default
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task Anonymized_patient_never_loads_an_external_reference_or_calls_xd()
    {
        var now = DateTimeOffset.Parse("2026-10-22T12:00:00Z");
        var patient = new Patient(Guid.NewGuid(), "Original identity", now);
        patient.Anonymize(PatientPrivacyService.AnonymizedName);
        var id = Guid.NewGuid();
        var appointment = new AppointmentView(
            id,
            patient.Id,
            patient.Name,
            Guid.NewGuid(),
            "Consultation",
            Guid.NewGuid(),
            "Practitioner",
            now.AddDays(-1),
            now.AddDays(-1).AddHours(1),
            35m,
            AppointmentStatus.Completed,
            1,
            null
        );
        store.Setup(x => x.GetAppointmentAsync(clinic, id, default)).ReturnsAsync(appointment);
        store.Setup(x => x.GetPatientAsync(clinic, patient.Id, default)).ReturnsAsync(patient);
        store
            .Setup(x => x.GetAppointmentPaymentAsync(clinic, id, default))
            .ReturnsAsync((CashMovementView?)null);
        var details = await Service(now).GetAppointmentAsync(clinic, id, true, default);
        Assert.Null(details.Xd.Customer);
        Assert.NotNull(details.Contact);
        Assert.Null(details.Contact.Phone);
        Assert.Null(details.Contact.Email);
        store.Verify(x => x.GetReferenceAsync(clinic, patient.Id, default), Times.Never);
        xd.VerifyNoOtherCalls();
    }

    private void SetupWorkspace(string zone = "Europe/Lisbon") =>
        store
            .Setup(x => x.GetWorkspaceAsync(clinic, default))
            .ReturnsAsync(new WorkspaceView(clinic, "Review", zone));
}
