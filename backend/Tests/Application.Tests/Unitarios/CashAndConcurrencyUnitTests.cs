using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Abstractions;
using GabineteFlow.Scheduling.Services;
using Moq;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class CashAndConcurrencyUnitTests
{
    private sealed class SteppingClock(params DateTimeOffset[] instants) : TimeProvider
    {
        private int index;

        public override DateTimeOffset GetUtcNow()
        {
            var current = instants[Math.Min(index, instants.Length - 1)];
            index++;
            return current;
        }
    }

    [Fact]
    public async Task Blind_cash_close_saves_under_lock_before_calling_xd_reconciliation()
    {
        var clinicId = Guid.NewGuid();
        var context = new ClinicContext(clinicId, "operator");
        var now = new DateTimeOffset(2031, 4, 15, 18, 0, 0, TimeSpan.Zero);
        var order = new List<string>();

        var store = new Mock<IClinicRepository>(MockBehavior.Strict);
        var xd = new Mock<IXdIntegrationService>(MockBehavior.Strict);
        xd.SetupGet(x => x.Capabilities).Returns(new XdCapabilities(true, false, Documents: true));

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
            .Callback(() => order.Add("CloseCashDay"))
            .ReturnsAsync(
                (
                    ClinicContext ctx,
                    BlindCashCloseRequest req,
                    DateTimeOffset closedAt,
                    string _,
                    CancellationToken _
                ) =>
                {
                    var date = new DateOnly(2031, 4, 15);
                    var summary = CashRegisterCalculator.Summarize(date, []);
                    var closure = CashRegisterCalculator.BuildClosure(
                        ctx.ClinicId,
                        date,
                        ctx.ActorId,
                        closedAt,
                        req,
                        summary
                    );
                    return (closure, summary);
                }
            );
        xd.SetupGet(x => x.HasVerifiedReconciliationScope).Returns(true);
        xd.Setup(x => x.GetDailyTotalsAsync(new DateOnly(2031, 4, 15), default))
            .Callback(() => order.Add("XdDailyTotals"))
            .ReturnsAsync([]);
        xd.Setup(x => x.GetDailyTotalsByEmployeeAsync(new DateOnly(2031, 4, 15), default))
            .Callback(() => order.Add("XdEmployeeTotals"))
            .ReturnsAsync([]);

        var clock = new Mock<TimeProvider>();
        clock.Setup(x => x.GetUtcNow()).Returns(now);

        var xdRepository = Mock.Of<IXdCustomerLinkRepository>();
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
            new BlindCashCloseRequest("2031-04-15", 0, 0, 0, null),
            default
        );

        Assert.Equal("Exato", result.Status);
        Assert.Equal(["CloseCashDay", "XdDailyTotals", "XdEmployeeTotals"], order);
    }

    [Fact]
    public async Task Xd_sync_rejects_when_lease_is_held_and_releases_lease_when_xd_throws()
    {
        var clinicId = Guid.NewGuid();
        var orgId = Guid.NewGuid();
        var connectionId = Guid.NewGuid();
        var context = new ClinicContext(clinicId, "operator");
        var store = new Mock<IClinicRepository>();
        var xdLinks = new Mock<IXdCustomerLinkRepository>();
        var xd = new Mock<IXdIntegrationService>();
        xd.SetupGet(x => x.ConnectionId).Returns(connectionId);
        xd.SetupGet(x => x.Capabilities).Returns(new XdCapabilities(true, true));
        store.Setup(x => x.GetOrganizationIdAsync(clinicId, default)).ReturnsAsync(orgId);
        xdLinks
            .Setup(x =>
                x.TryAcquireXdSyncLeaseAsync(
                    orgId,
                    connectionId,
                    It.IsAny<string>(),
                    It.IsAny<TimeSpan>(),
                    default
                )
            )
            .ReturnsAsync(false);

        var app = new ClinicApplication(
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
        await Assert.ThrowsAsync<ConflictException>(() => app.SyncAllXdCustomersAsync(context, default));
        xd.Verify(x => x.GetAllCustomersAsync(It.IsAny<CancellationToken>()), Times.Never);

        // When lease is acquired and XD fails, the lease must still be released in finally.
        xdLinks
            .Setup(x =>
                x.TryAcquireXdSyncLeaseAsync(
                    orgId,
                    connectionId,
                    It.IsAny<string>(),
                    It.IsAny<TimeSpan>(),
                    default
                )
            )
            .ReturnsAsync(true);
        xd.Setup(x => x.GetAllCustomersAsync(default)).ThrowsAsync(new XdUnavailableException());

        await Assert.ThrowsAsync<XdUnavailableException>(() => app.SyncAllXdCustomersAsync(context, default));
        xdLinks.Verify(
            x =>
                x.ReleaseXdSyncLeaseAsync(
                    orgId,
                    connectionId,
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public void XdContactState_tracks_version_and_expected_version_across_mutations()
    {
        var state = new XdContactState(Guid.NewGuid(), Guid.NewGuid(), XdContactField.Phone);
        Assert.Equal(1, state.Version);
        Assert.Equal(1, state.ExpectedVersion);

        state.BeginWrite("912000001", "912000002", "s1");
        Assert.Equal(2, state.Version);
        Assert.Equal(1, state.ExpectedVersion);

        state.AcceptVersion();
        Assert.Equal(2, state.ExpectedVersion);

        state.WriteConfirmed("s2");
        Assert.Equal(3, state.Version);
        Assert.Equal(2, state.ExpectedVersion);
    }

    [Fact]
    public void Patient_deactivate_and_clinic_updates_increment_version()
    {
        var patient = new Patient(Guid.NewGuid(), "Ana", DateTimeOffset.UtcNow);
        Assert.Equal(1, patient.Version);
        patient.Deactivate();
        Assert.Equal(2, patient.Version);
        patient.Deactivate();
        Assert.Equal(2, patient.Version);

        var clinic = new Clinic(Guid.NewGuid(), "Sede", "Europe/Lisbon");
        Assert.Equal(1, clinic.Version);
        clinic.Update("Sede 2", "UTC");
        Assert.Equal(2, clinic.Version);
        clinic.UpdateTicketWidth(58);
        Assert.Equal(3, clinic.Version);
    }

    [Fact]
    public async Task Sales_and_voids_crossing_midnight_derive_day_and_timestamp_from_the_same_clock_read()
    {
        var clinicId = Guid.NewGuid();
        var article = new Article(clinicId, "Creme", 15m, 23m, ArticleKind.Product);
        var beforeMidnight = new DateTimeOffset(2031, 6, 30, 23, 59, 59, TimeSpan.Zero);
        var afterMidnight = new DateTimeOffset(2031, 7, 1, 0, 0, 1, TimeSpan.Zero);

        var salesStore = new Mock<ISalesRepository>();
        var clinics = new Mock<IClinicRepository>();
        clinics
            .Setup(x => x.GetWorkspaceAsync(clinicId, default))
            .ReturnsAsync(new WorkspaceView(clinicId, "Sede", "UTC"));
        salesStore.Setup(x => x.FindSaleByKeyAsync(clinicId, "k1", default)).ReturnsAsync((SaleView?)null);
        salesStore
            .Setup(x => x.LoadSaleItemsAsync(clinicId, It.IsAny<IReadOnlyList<SaleItem>>(), default))
            .ReturnsAsync([(article, 1)]);

        DateOnly capturedSellDay = default;
        DateTimeOffset capturedMovementAt = default;
        salesStore
            .Setup(x =>
                x.AddSaleAsync(
                    It.IsAny<ClinicContext>(),
                    It.IsAny<Sale>(),
                    It.IsAny<CashMovement>(),
                    It.IsAny<DateOnly>(),
                    default
                )
            )
            .Callback<ClinicContext, Sale, CashMovement, DateOnly, CancellationToken>(
                (_, _, m, day, _) =>
                {
                    capturedSellDay = day;
                    capturedMovementAt = m.CreatedAt;
                }
            )
            .ReturnsAsync(true);
        salesStore
            .Setup(x => x.GetSaleAsync(clinicId, It.IsAny<Guid>(), default))
            .ReturnsAsync(
                (Guid _, Guid id, CancellationToken _) =>
                    new SaleView(
                        id,
                        Sale.ReferenceOf(id),
                        null,
                        null,
                        PaymentMethod.Cash,
                        15m,
                        beforeMidnight,
                        null,
                        null,
                        []
                    )
            );

        // Even if the clock advances past midnight on a second call, SellAsync reads it once.
        var sellClock = new SteppingClock(beforeMidnight, afterMidnight);
        var service = new SalesService(salesStore.Object, clinics.Object, sellClock);
        await service.SellAsync(
            new ClinicContext(clinicId, "op"),
            new CreateSale(PaymentMethod.Cash, [new SaleItem(article.Id, 1)], null),
            "k1",
            default
        );
        Assert.Equal(DateOnly.FromDateTime(capturedMovementAt.UtcDateTime), capturedSellDay);

        DateOnly capturedVoidDay = default;
        DateTimeOffset capturedVoidAt = default;
        salesStore
            .Setup(x =>
                x.VoidSaleAsync(
                    It.IsAny<ClinicContext>(),
                    It.IsAny<Guid>(),
                    "Engano",
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<DateOnly>(),
                    default
                )
            )
            .Callback<ClinicContext, Guid, string, DateTimeOffset, DateOnly, CancellationToken>(
                (_, _, _, at, day, _) =>
                {
                    capturedVoidAt = at;
                    capturedVoidDay = day;
                }
            )
            .Returns(Task.CompletedTask);

        var voidClock = new SteppingClock(beforeMidnight, afterMidnight);
        var voidService = new SalesService(salesStore.Object, clinics.Object, voidClock);
        await voidService.VoidAsync(
            new ClinicContext(clinicId, "admin"),
            Guid.NewGuid(),
            new VoidSale("Engano"),
            default
        );
        Assert.Equal(DateOnly.FromDateTime(capturedVoidAt.UtcDateTime), capturedVoidDay);
    }

    [Theory]
    [InlineData("2026-03-29", "Europe/Lisbon")] // DST spring forward (23h day)
    [InlineData("2026-10-25", "Europe/Lisbon")] // DST fall back (25h day)
    [InlineData("2026-11-20", "Europe/Lisbon")] // Standard day
    public void DayWindowUtc_returns_half_open_microsecond_clean_midnight_boundaries(
        string dateText,
        string timeZoneId
    )
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        var date = DateOnly.Parse(dateText);
        var (from, to) = CashRegisterCalculator.DayWindowUtc(date, zone);
        var (nextFrom, _) = CashRegisterCalculator.DayWindowUtc(date.AddDays(1), zone);

        Assert.Equal(nextFrom, to);
        Assert.Equal(0, from.Ticks % TimeSpan.TicksPerSecond);
        Assert.Equal(0, to.Ticks % TimeSpan.TicksPerSecond);
    }

    [Theory]
    // Non-UTC clinic already on the next day while UTC is still today.
    [InlineData("Pacific/Auckland", "2026-11-30T11:30:00+00:00", "2026-12-01", true)]
    [InlineData("Pacific/Auckland", "2026-11-30T11:30:00+00:00", "2026-12-02", false)]
    // Same instant: UTC date is still 30/11 but Auckland is already on 01/12.
    [InlineData("Pacific/Auckland", "2026-11-30T10:30:00+00:00", "2026-12-01", false)]
    [InlineData("Pacific/Auckland", "2026-11-30T10:30:00+00:00", "2026-11-30", true)]
    // DST fall-back day in Lisbon: local today is still 25/10.
    [InlineData("Europe/Lisbon", "2026-10-25T00:30:00+00:00", "2026-10-26", false)]
    [InlineData("Europe/Lisbon", "2026-10-25T00:30:00+00:00", "2026-10-25", true)]
    // Past days always close, even far in the past.
    [InlineData("Europe/Lisbon", "2026-11-30T12:00:00+00:00", "2020-01-01", true)]
    [InlineData("UTC", "2026-11-30T23:59:00+00:00", "2026-11-30", true)]
    [InlineData("UTC", "2026-11-30T23:59:00+00:00", "2026-12-01", false)]
    public void RejectFutureClosureDate_compares_with_the_clinic_local_day(
        string zoneId,
        string closedAtText,
        string closureDateText,
        bool allowed
    )
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        var act = () =>
            CashRegisterCalculator.RejectFutureClosureDate(
                DateOnly.Parse(closureDateText),
                DateTimeOffset.Parse(closedAtText),
                zone
            );
        if (allowed)
        {
            act();
        }
        else
        {
            var ex = Assert.Throws<DomainException>(act);
            Assert.Equal("Não é possível fechar um dia futuro. Indique uma data até hoje.", ex.Message);
        }
    }

    [Fact]
    public void NextCashDayNotice_formats_pt_pt_notice_only_when_rolled_over_to_next_day()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Lisbon");
        var createdAt = new DateTimeOffset(2026, 11, 20, 19, 30, 0, TimeSpan.Zero);
        var today = new DateOnly(2026, 11, 20);
        var tomorrow = new DateOnly(2026, 11, 21);

        Assert.Null(CashRegisterCalculator.NextCashDayNotice(today, createdAt, zone, true));
        Assert.Null(CashRegisterCalculator.NextCashDayNotice(today, createdAt, zone, false));
        Assert.Equal(
            "Caixa de hoje já fechada: pagamento registado na caixa de amanhã, 21/11.",
            CashRegisterCalculator.NextCashDayNotice(tomorrow, createdAt, zone, true)
        );
        Assert.Equal(
            "Caixa de hoje já fechada: movimento registado na caixa de amanhã, 21/11.",
            CashRegisterCalculator.NextCashDayNotice(tomorrow, createdAt, zone, false)
        );
    }
}
