using System.Globalization;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Services;
using Moq;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class CashCloseRefundTests
{
    [Theory]
    [InlineData(PaymentMethod.Card)]
    [InlineData(PaymentMethod.MbWay)]
    public async Task Electronic_refunds_above_receipts_close_exactly_with_a_negative_net_total(
        PaymentMethod method
    )
    {
        var context = new ClinicContext(Guid.NewGuid(), "operator");
        var now = new DateTimeOffset(2031, 1, 8, 12, 0, 0, TimeSpan.Zero);
        var store = new Mock<IClinicRepository>(MockBehavior.Strict);
        var xd = new Mock<IXdIntegrationService>(MockBehavior.Strict);
        xd.SetupGet(x => x.Capabilities).Returns(new XdCapabilities(false, false));
        var movements = new CashMovementView[]
        {
            new(
                Guid.NewGuid(),
                null,
                null,
                null,
                CashMovementType.Income,
                method,
                20m,
                "Receipt",
                now,
                context.ActorId
            ),
            new(
                Guid.NewGuid(),
                null,
                null,
                null,
                CashMovementType.Expense,
                method,
                50m,
                "Refund of an earlier sale",
                now,
                context.ActorId,
                Guid.NewGuid()
            ),
        };
        CashClosure? saved = null;
        store
            .Setup(x =>
                x.CloseCashDayAsync(
                    context,
                    It.IsAny<BlindCashCloseRequest>(),
                    now,
                    It.IsAny<string>(),
                    default
                )
            )
            .ReturnsAsync(
                (
                    ClinicContext ctx,
                    BlindCashCloseRequest req,
                    DateTimeOffset closedAt,
                    string _,
                    CancellationToken _
                ) =>
                {
                    var date = CashRegisterCalculator.ParseOrToday(req.Date, closedAt, TimeZoneInfo.Utc);
                    var summary = CashRegisterCalculator.Summarize(date, movements);
                    saved = CashRegisterCalculator.BuildClosure(
                        ctx.ClinicId,
                        date,
                        ctx.ActorId,
                        closedAt,
                        req,
                        summary
                    );
                    return (saved, summary);
                }
            );
        var clock = new Mock<TimeProvider>();
        clock.Setup(x => x.GetUtcNow()).Returns(now);

        var xdRepository = new Mock<IXdCustomerLinkRepository>(MockBehavior.Strict).Object;
        var result = await new ClinicApplication(
            store.Object,
            store.Object,
            store.Object,
            store.Object,
            xdRepository,
            xd.Object,
            clock.Object,
            modules: null,
            new AppointmentApplication(store.Object, clock.Object),
            new CashRegisterApplicationService(
                store.Object,
                store.Object,
                store.Object,
                xd.Object,
                clock.Object
            ),
            new ClinicalRecordsApplicationService(store.Object, store.Object, store.Object, clock.Object),
            new XdCustomerSyncApplicationService(store.Object, xdRepository, xd.Object, clock.Object),
            new ClinicCatalogApplicationService(store.Object)
        ).PerformBlindCashCloseAsync(
            context,
            new BlindCashCloseRequest(
                "2031-01-08",
                0,
                method == PaymentMethod.Card ? -30 : 0,
                method == PaymentMethod.MbWay ? -30 : 0,
                null
            ),
            default
        );

        Assert.Equal("Exato", result.Status);
        Assert.Equal(0m, result.TotalDifference);
        Assert.Equal(-30m, result.TotalCounted);
        Assert.NotNull(saved);
        Assert.Equal(-30m, saved.CountedCard + saved.CountedMbWay);
        Assert.Equal(-30m, saved.ExpectedCard + saved.ExpectedMbWay);
    }

    [Theory]
    [InlineData("-0.01", "0", "0")]
    [InlineData("1000000000", "0", "0")]
    [InlineData("0", "-1000000000", "0")]
    [InlineData("0", "0", "-1000000000")]
    [InlineData("0", "1000000000", "0")]
    [InlineData("0", "0", "1000000000")]
    public async Task Invalid_counts_are_rejected_before_reading_or_saving(
        string cash,
        string card,
        string mbWay
    )
    {
        var store = new Mock<IClinicRepository>(MockBehavior.Strict);
        var xd = new Mock<IXdIntegrationService>(MockBehavior.Strict);
        var xdRepository = new Mock<IXdCustomerLinkRepository>(MockBehavior.Strict).Object;
        var service = new ClinicApplication(
            store.Object,
            store.Object,
            store.Object,
            store.Object,
            xdRepository,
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
            new XdCustomerSyncApplicationService(store.Object, xdRepository, xd.Object, TimeProvider.System),
            new ClinicCatalogApplicationService(store.Object)
        );
        await Assert.ThrowsAsync<DomainException>(() =>
            service.PerformBlindCashCloseAsync(
                new ClinicContext(Guid.NewGuid(), "operator"),
                new BlindCashCloseRequest(
                    "2031-01-08",
                    decimal.Parse(cash, CultureInfo.InvariantCulture),
                    decimal.Parse(card, CultureInfo.InvariantCulture),
                    decimal.Parse(mbWay, CultureInfo.InvariantCulture),
                    null
                ),
                default
            )
        );
        store.VerifyNoOtherCalls();
        xd.VerifyNoOtherCalls();
    }
}
