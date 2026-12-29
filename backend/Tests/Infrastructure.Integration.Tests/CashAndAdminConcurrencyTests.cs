using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Domain.Exceptions;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Repositories;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Moq;
using Npgsql;

namespace GabineteFlow.Infrastructure.Integration.Tests;

/// <summary>
/// Two-connection PostgreSQL concurrency regressions with SaveChanges barriers covering cash closure,
/// manual movements/reopen, XD sync leases/erasure, subscription modules, patient anonymization,
/// Admin integrations and article catalogue locks.
/// </summary>
public sealed partial class CashAndAdminConcurrencyTests(PostgresFixture fixture)
    : IClassFixture<PostgresFixture>
{
    private sealed class PauseSave : SaveChangesInterceptor
    {
        public TaskCompletionSource Reached { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Continue { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken ct = default
        )
        {
            Reached.TrySetResult();
            await Continue.Task.WaitAsync(ct);
            return result;
        }
    }

    private ApplicationDbContext AppDb(params IInterceptor[] interceptors)
    {
        return new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(fixture.Connection)
                .AddInterceptors(interceptors)
                .Options
        );
    }

    private AdminDbContext AdminDb(params IInterceptor[] interceptors)
    {
        return new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>()
                .UseNpgsql(fixture.Connection)
                .AddInterceptors(interceptors)
                .Options
        );
    }

    private static DateOnly UniqueDay(int offset)
    {
        return new DateOnly(2034, 1, 1).AddDays(offset);
    }

    private sealed class FixedClock(DateTimeOffset instant) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()
        {
            return instant;
        }
    }

    // Finding 1: blind close computes Expected* inside CashDayLock so concurrent sales are never lost.
    [PostgresFact]
    public async Task Blind_cash_close_under_CashDayLock_includes_concurrent_sale_or_blocks_it()
    {
        var day = UniqueDay(Random.Shared.Next(1, 500));
        var noon = new DateTimeOffset(day.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero);
        var context = new ClinicContext(fixture.ClinicId, "cash-close-race");
        var clock = new FixedClock(noon);

        await using var setup = AppDb();
        var article = await new SalesRepository(setup, clock).AddArticleAsync(
            context,
            new CreateArticle("Produto corrida", 25m, 23m, ArticleKind.Product),
            default
        );

        var pause = new PauseSave();
        await using var saleDb = AppDb(pause);
        await using var closeDb = AppDb();

        var saleRepo = new SalesRepository(saleDb, clock);
        var loaded = await saleRepo.LoadSaleItemsAsync(
            fixture.ClinicId,
            [new SaleItem(article.Id, 1)],
            default
        );
        var sale = Sale.Create(
            fixture.ClinicId,
            loaded,
            PaymentMethod.Cash,
            null,
            context.ActorId,
            noon,
            $"key-{Guid.NewGuid():N}"
        );
        var movement = CashMovement.Create(
            fixture.ClinicId,
            CashMovementType.Income,
            PaymentMethod.Cash,
            25m,
            $"Venda {sale.Reference}",
            context.ActorId,
            noon,
            saleId: sale.Id
        );

        var saleTask = Record.ExceptionAsync(() =>
            saleRepo.AddSaleAsync(context, sale, movement, day, default)
        );
        await pause.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var closeRepo = new ClinicRepository(closeDb, clock);
        var closeTask = closeRepo.CloseCashDayAsync(
            context,
            new BlindCashCloseRequest(day.ToString("yyyy-MM-dd"), 25m, 0m, 0m, null),
            noon,
            "Fechado",
            default
        );

        try
        {
            await Task.Delay(200);
            Assert.False(closeTask.IsCompleted);
        }
        finally
        {
            pause.Continue.TrySetResult();
            await Task.WhenAll(saleTask, closeTask).WaitAsync(TimeSpan.FromSeconds(10));
        }

        Assert.Null(await saleTask);
        var (closure, _) = await closeTask;
        Assert.Equal(25m, closure.ExpectedCash);
        Assert.Equal("Exato", closure.Status);
    }

    // A voided XD-channel sale must net to zero on the same fiscal channel: the reversal inherits
    // the original income movement's FiscalChannel instead of silently falling back to SemDocumento.
    [PostgresFact]
    public async Task Voided_xd_sale_reconciles_to_zero_on_the_same_channel()
    {
        var day = UniqueDay(3600 + Random.Shared.Next(0, 200));
        var noon = new DateTimeOffset(day.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero);
        var context = new ClinicContext(fixture.ClinicId, "xd-void");
        var clock = new FixedClock(noon);
        var dateString = day.ToString("yyyy-MM-dd");

        Guid saleId;
        await using (var setup = AppDb())
        {
            var repo = new SalesRepository(setup, clock);
            var article = await repo.AddArticleAsync(
                context,
                new("Produto XD", 25m, 23m, ArticleKind.Product),
                default
            );
            var loaded = await repo.LoadSaleItemsAsync(fixture.ClinicId, [new(article.Id, 1)], default);
            var sale = Sale.Create(
                fixture.ClinicId,
                loaded,
                PaymentMethod.Card,
                null,
                context.ActorId,
                noon,
                $"xd-{Guid.NewGuid():N}"
            );
            var income = CashMovement.Create(
                fixture.ClinicId,
                CashMovementType.Income,
                PaymentMethod.Card,
                25m,
                $"Venda {sale.Reference}",
                context.ActorId,
                noon,
                saleId: sale.Id
            );
            income.AssignFiscalChannel(FiscalChannel.Xd);
            Assert.True(await repo.AddSaleAsync(context, sale, income, day, default));
            saleId = sale.Id;

            // Any Moloni-channel movement marks invoicing as in use, switching reconciliation
            // to per-channel XD math (income minus sale-linked expenses on FiscalChannel.Xd).
            var moloni = CashMovement.Create(
                fixture.ClinicId,
                CashMovementType.Income,
                PaymentMethod.Cash,
                10m,
                "Atividade Moloni",
                context.ActorId,
                noon,
                cashDate: day
            );
            moloni.AssignFiscalChannel(FiscalChannel.Moloni);
            setup.CashMovements.Add(moloni);
            await setup.SaveChangesAsync();
        }

        var xd = new Mock<IXdIntegrationService>();
        xd.SetupGet(x => x.Capabilities).Returns(new XdCapabilities(true, true, false, true));
        xd.Setup(x => x.GetDailyTotalsAsync(day, default)).ReturnsAsync(Array.Empty<XdMethodTotal>());
        xd.Setup(x => x.GetDailyTotalsByEmployeeAsync(day, default))
            .ReturnsAsync(Array.Empty<XdEmployeeDailyTotal>());

        CashRegisterApplicationService Service(ApplicationDbContext db) =>
            new(
                new CashRegisterRepository(db, clock),
                new WorkspaceCatalogRepository(db, clock),
                new ReportsRepository(db),
                xd.Object,
                clock
            );

        await using (var db = AppDb())
        {
            xd.SetupGet(x => x.HasVerifiedReconciliationScope).Returns(true);
            var before = await Service(db).GetCashReconciliationAsync(fixture.ClinicId, dateString, default);
            Assert.True(before.XdConnected);
            Assert.Equal(25m, before.Difference);
            Assert.Contains(before.Discrepancies, d => d.Contains("superior"));
        }

        await using (var voidDb = AppDb())
            await new SalesRepository(voidDb, clock).VoidSaleAsync(
                context,
                saleId,
                "Devolução XD",
                noon.AddHours(1),
                day,
                default
            );

        await using (var db = AppDb())
        {
            var channels = await db
                .CashMovements.AsNoTracking()
                .Where(x => x.ClinicId == fixture.ClinicId && x.SaleId == saleId)
                .Select(x => new { x.Type, x.FiscalChannel })
                .ToListAsync();
            Assert.Equal(2, channels.Count);
            Assert.All(channels, x => Assert.Equal(FiscalChannel.Xd, x.FiscalChannel));

            xd.SetupGet(x => x.HasVerifiedReconciliationScope).Returns(true);
            var after = await Service(db).GetCashReconciliationAsync(fixture.ClinicId, dateString, default);
            Assert.True(after.XdConnected);
            Assert.Equal(0m, after.Difference);
            Assert.Empty(after.Discrepancies);

            xd.SetupGet(x => x.HasVerifiedReconciliationScope).Returns(false);
            var unverified = await Service(db)
                .GetCashReconciliationAsync(fixture.ClinicId, dateString, default);
            Assert.False(unverified.XdConnected);
            Assert.Equal(0m, unverified.Difference);
            Assert.Contains(unverified.Discrepancies, d => d.Contains("âmbito"));
        }
    }

    // Finding 2a & 2b & 2c & 2d: CashDayLock on movements, float race, post-close rejection, idempotency, double reopen.
    [PostgresFact]
    public async Task Concurrent_cash_opening_and_manual_cash_float_have_one_winner()
    {
        var day = UniqueDay(Random.Shared.Next(600, 1100));
        var noon = new DateTimeOffset(day.ToDateTime(new TimeOnly(10, 0)), TimeSpan.Zero);
        var context = new ClinicContext(fixture.ClinicId, "float-race");
        var clock = new FixedClock(noon);
        var tz = TimeZoneInfo.FindSystemTimeZoneById("Europe/Lisbon");

        var pause = new PauseSave();
        await using var openDb = AppDb(pause);
        await using var moveDb = AppDb();

        var openTask = Record.ExceptionAsync(() =>
            new CashOpeningRepository(openDb).OpenAsync(context, 40m, day, tz, noon, default)
        );
        await pause.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var manualFloat = CashMovement.Create(
            fixture.ClinicId,
            CashMovementType.Float,
            PaymentMethod.Cash,
            40m,
            "Fundo manual",
            context.ActorId,
            noon
        );
        var moveTask = Record.ExceptionAsync(() =>
            new ClinicRepository(moveDb, clock).AddCashMovementWithIdempotencyAsync(
                context,
                manualFloat,
                default
            )
        );

        try
        {
            await Task.Delay(200);
            Assert.False(moveTask.IsCompleted);
        }
        finally
        {
            pause.Continue.TrySetResult();
            await Task.WhenAll(openTask, moveTask).WaitAsync(TimeSpan.FromSeconds(10));
        }

        Assert.Null(await openTask);
        Assert.IsType<ConflictException>(await moveTask);
    }

    [PostgresFact]
    public async Task Manual_movement_idempotency_post_close_rejection_and_concurrent_reopen_are_enforced()
    {
        var day = UniqueDay(Random.Shared.Next(1200, 1700));
        var noon = new DateTimeOffset(day.ToDateTime(new TimeOnly(11, 0)), TimeSpan.Zero);
        var context = new ClinicContext(fixture.ClinicId, "cash-guards");
        var clock = new FixedClock(noon);
        var key = $"mv-{Guid.NewGuid():N}";

        await using var db1 = AppDb();
        var repo = new ClinicRepository(db1, clock);
        var first = await repo.AddCashMovementWithIdempotencyAsync(
            context,
            CashMovement.Create(
                fixture.ClinicId,
                CashMovementType.Income,
                PaymentMethod.Cash,
                15m,
                "Entrada idempotente",
                context.ActorId,
                noon,
                idempotencyKey: key
            ),
            default
        );
        Assert.False(first.Replayed);

        var replay = await repo.AddCashMovementWithIdempotencyAsync(
            context,
            CashMovement.Create(
                fixture.ClinicId,
                CashMovementType.Income,
                PaymentMethod.Cash,
                15m,
                "Entrada idempotente",
                context.ActorId,
                noon,
                idempotencyKey: key
            ),
            default
        );
        Assert.True(replay.Replayed);
        Assert.Equal(first.Movement.Id, replay.Movement.Id);

        await Assert.ThrowsAsync<ConflictException>(() =>
            repo.AddCashMovementWithIdempotencyAsync(
                context,
                CashMovement.Create(
                    fixture.ClinicId,
                    CashMovementType.Income,
                    PaymentMethod.Cash,
                    99m,
                    "Outro valor",
                    context.ActorId,
                    noon,
                    idempotencyKey: key
                ),
                default
            )
        );

        await repo.CloseCashDayAsync(
            context,
            new BlindCashCloseRequest(day.ToString("yyyy-MM-dd"), 15m, 0m, 0m, null),
            noon,
            "Fechado",
            default
        );

        // Owner decision (P1): a manual movement after today's cash is closed rolls over to tomorrow's cash
        // without altering the closed day, and returns a clear PT-PT notice.
        var nextDay = day.AddDays(1);
        var postCloseKey = $"mv-next-{Guid.NewGuid():N}";
        var postClose = await repo.AddCashMovementWithIdempotencyAsync(
            context,
            CashMovement.Create(
                fixture.ClinicId,
                CashMovementType.Expense,
                PaymentMethod.Cash,
                5m,
                "Após fecho",
                context.ActorId,
                noon,
                idempotencyKey: postCloseKey
            ),
            default
        );
        Assert.False(postClose.Replayed);
        Assert.Equal(nextDay, postClose.Movement.CashDate);
        Assert.Equal(
            $"Caixa de hoje já fechada: movimento registado na caixa de amanhã, {nextDay.ToString("dd/MM", System.Globalization.CultureInfo.InvariantCulture)}.",
            postClose.Movement.Notice
        );

        var postCloseReplay = await repo.AddCashMovementWithIdempotencyAsync(
            context,
            CashMovement.Create(
                fixture.ClinicId,
                CashMovementType.Expense,
                PaymentMethod.Cash,
                5m,
                "Após fecho",
                context.ActorId,
                noon,
                idempotencyKey: postCloseKey
            ),
            default
        );
        Assert.True(postCloseReplay.Replayed);
        Assert.Equal(postClose.Movement.Id, postCloseReplay.Movement.Id);
        Assert.Equal(nextDay, postCloseReplay.Movement.CashDate);
        Assert.Equal(postClose.Movement.Notice, postCloseReplay.Movement.Notice);

        var tz = TimeZoneInfo.FindSystemTimeZoneById("Europe/Lisbon");
        var (dayFrom, dayTo) = CashRegisterCalculator.DayWindowUtc(day, tz);
        var (nextFrom, nextTo) = CashRegisterCalculator.DayWindowUtc(nextDay, tz);
        var todayMovements = await repo.ListCashMovementsAsync(
            fixture.ClinicId,
            day,
            dayFrom,
            dayTo,
            default
        );
        var tomorrowMovements = await repo.ListCashMovementsAsync(
            fixture.ClinicId,
            nextDay,
            nextFrom,
            nextTo,
            default
        );
        Assert.DoesNotContain(todayMovements, x => x.Id == postClose.Movement.Id);
        Assert.Contains(tomorrowMovements, x => x.Id == postClose.Movement.Id);

        // No movement may ever be added to a closed day: if tomorrow is also closed, 409 is returned.
        await repo.CloseCashDayAsync(
            context,
            new BlindCashCloseRequest(nextDay.ToString("yyyy-MM-dd"), 0m, 0m, 0m, null),
            noon.AddDays(1),
            "Fechado",
            default
        );
        await Assert.ThrowsAsync<ConflictException>(() =>
            repo.AddCashMovementWithIdempotencyAsync(
                context,
                CashMovement.Create(
                    fixture.ClinicId,
                    CashMovementType.Expense,
                    PaymentMethod.Cash,
                    3m,
                    "Ambos fechados",
                    context.ActorId,
                    noon
                ),
                default
            )
        );

        var pause = new PauseSave();
        await using var reopenDb1 = AppDb(pause);
        await using var reopenDb2 = AppDb();
        var r1 = Record.ExceptionAsync(() =>
            new ClinicRepository(reopenDb1, clock).ReopenCashClosureAsync(
                context,
                day,
                "Motivo 1",
                noon.AddMinutes(5),
                default
            )
        );
        await pause.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var r2 = Record.ExceptionAsync(() =>
            new ClinicRepository(reopenDb2, clock).ReopenCashClosureAsync(
                context,
                day,
                "Motivo 2",
                noon.AddMinutes(6),
                default
            )
        );
        try
        {
            await Task.Delay(200);
            Assert.False(r2.IsCompleted);
        }
        finally
        {
            pause.Continue.TrySetResult();
            await Task.WhenAll(r1, r2).WaitAsync(TimeSpan.FromSeconds(10));
        }

        Assert.Null(await r1);
        Assert.True(await r2 is NotFoundException or ConflictException);
        await using var verify = AppDb();
        var closed = await verify
            .CashClosures.AsNoTracking()
            .SingleAsync(x => x.ClinicId == fixture.ClinicId && x.Date == day);
        Assert.Equal("Motivo 1", closed.ReopenReason);
        var reopenAudits = await verify
            .AuditEntries.AsNoTracking()
            .CountAsync(x => x.ResourceId == closed.Id && x.Action == "CashClosure.Reopened");
        Assert.Equal(1, reopenAudits);
    }

    // Owner decision (P1): appointment payments after today's cash close land on tomorrow's cash,
    // mark the appointment paid, replay idempotently, and race safely with CloseCashDayAsync.
    [PostgresFact]
    public async Task Payment_after_close_lands_on_next_day_replays_idempotently_and_races_safely_with_close()
    {
        var tz = TimeZoneInfo.FindSystemTimeZoneById("Europe/Lisbon");
        var context = new ClinicContext(fixture.ClinicId, "cash-p1");

        async Task<Appointment> SeedAppointmentAsync(DateTimeOffset at, decimal price)
        {
            await using var setup = AppDb();
            var orgId = await setup
                .ClinicOrganizations.Where(x => x.ClinicId == fixture.ClinicId)
                .Select(x => x.OrganizationId)
                .SingleAsync();
            var patient = new Patient(orgId, $"Utente {Guid.NewGuid():N}"[..24], at);
            var service = new Service(fixture.ClinicId, $"Consulta {Guid.NewGuid():N}"[..24], 30, price);
            var practitioner = new Practitioner(fixture.ClinicId, $"Dr {Guid.NewGuid():N}"[..20]);
            var appointment = Appointment.Schedule(
                fixture.ClinicId,
                patient,
                service,
                practitioner,
                at.AddHours(1),
                null,
                null,
                null
            );
            setup.AddRange(patient, service, practitioner, appointment);
            await setup.SaveChangesAsync();
            return appointment;
        }

        // Case 1: Payment after close lands on next day, marks appointment paid, and replays idempotently.
        var day1 = UniqueDay(Random.Shared.Next(1800, 2100));
        var nextDay1 = day1.AddDays(1);
        var noon1 = new DateTimeOffset(day1.ToDateTime(new TimeOnly(14, 0)), TimeSpan.Zero);
        var appt1 = await SeedAppointmentAsync(noon1, 35m);

        await using (var db = AppDb())
        {
            var repo = new ClinicRepository(db, new FixedClock(noon1));
            await repo.CloseCashDayAsync(
                context,
                new BlindCashCloseRequest(day1.ToString("yyyy-MM-dd"), 0m, 0m, 0m, null),
                noon1,
                "Fechado",
                default
            );

            var payKey = $"pay-{Guid.NewGuid():N}";
            var created = await repo.AddCashMovementWithIdempotencyAsync(
                context,
                CashMovement.Create(
                    fixture.ClinicId,
                    CashMovementType.Income,
                    PaymentMethod.Cash,
                    35m,
                    "Pagamento consulta após fecho",
                    context.ActorId,
                    noon1,
                    appt1.Id,
                    appt1.PatientId,
                    idempotencyKey: payKey
                ),
                default
            );
            Assert.False(created.Replayed);
            Assert.Equal(nextDay1, created.Movement.CashDate);
            Assert.Equal(
                $"Caixa de hoje já fechada: pagamento registado na caixa de amanhã, {nextDay1.ToString("dd/MM", System.Globalization.CultureInfo.InvariantCulture)}.",
                created.Movement.Notice
            );

            var replayed = await repo.AddCashMovementWithIdempotencyAsync(
                context,
                CashMovement.Create(
                    fixture.ClinicId,
                    CashMovementType.Income,
                    PaymentMethod.Cash,
                    35m,
                    "Pagamento consulta após fecho",
                    context.ActorId,
                    noon1.AddMinutes(5),
                    appt1.Id,
                    appt1.PatientId,
                    idempotencyKey: payKey
                ),
                default
            );
            Assert.True(replayed.Replayed);
            Assert.Equal(created.Movement.Id, replayed.Movement.Id);
            Assert.Equal(nextDay1, replayed.Movement.CashDate);
            Assert.Equal(created.Movement.Notice, replayed.Movement.Notice);

            Assert.True(
                await db
                    .Appointments.Where(x => x.Id == appt1.Id)
                    .Select(x => x.PaymentRecorded)
                    .SingleAsync()
            );
            var (d1From, d1To) = CashRegisterCalculator.DayWindowUtc(day1, tz);
            var (n1From, n1To) = CashRegisterCalculator.DayWindowUtc(nextDay1, tz);
            Assert.DoesNotContain(
                await repo.ListCashMovementsAsync(fixture.ClinicId, day1, d1From, d1To, default),
                x => x.Id == created.Movement.Id
            );
            Assert.Contains(
                await repo.ListCashMovementsAsync(fixture.ClinicId, nextDay1, n1From, n1To, default),
                x => x.Id == created.Movement.Id
            );
        }

        // Case 2a: Payment wins lock before close -> counted in today's close.
        var day2 = UniqueDay(Random.Shared.Next(2150, 2400));
        var noon2 = new DateTimeOffset(day2.ToDateTime(new TimeOnly(15, 0)), TimeSpan.Zero);
        var appt2 = await SeedAppointmentAsync(noon2, 40m);
        var pausePay = new PauseSave();
        await using (var payDb = AppDb(pausePay))
        await using (var closeDb = AppDb())
        {
            var payTask = new ClinicRepository(
                payDb,
                new FixedClock(noon2)
            ).AddCashMovementWithIdempotencyAsync(
                context,
                CashMovement.Create(
                    fixture.ClinicId,
                    CashMovementType.Income,
                    PaymentMethod.Cash,
                    40m,
                    "Pagamento antes do fecho",
                    context.ActorId,
                    noon2,
                    appt2.Id,
                    appt2.PatientId
                ),
                default
            );
            await pausePay.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var closeTask = new ClinicRepository(closeDb, new FixedClock(noon2)).CloseCashDayAsync(
                context,
                new BlindCashCloseRequest(day2.ToString("yyyy-MM-dd"), 40m, 0m, 0m, null),
                noon2,
                "Fechado",
                default
            );
            try
            {
                await Task.Delay(200);
                Assert.False(closeTask.IsCompleted);
            }
            finally
            {
                pausePay.Continue.TrySetResult();
            }

            var paid = await payTask;
            var (closure, _) = await closeTask;
            Assert.Equal(day2, paid.Movement.CashDate);
            Assert.Null(paid.Movement.Notice);
            Assert.Equal(40m, closure.ExpectedCash);
        }

        // Case 2b: Close wins lock before payment -> today closes at 0, payment lands cleanly on tomorrow's cash.
        var day3 = UniqueDay(Random.Shared.Next(2450, 2700));
        var nextDay3 = day3.AddDays(1);
        var noon3 = new DateTimeOffset(day3.ToDateTime(new TimeOnly(16, 0)), TimeSpan.Zero);
        var appt3 = await SeedAppointmentAsync(noon3, 55m);
        var pauseClose = new PauseSave();
        await using (var closeDb = AppDb(pauseClose))
        await using (var payDb = AppDb())
        {
            var closeTask = new ClinicRepository(closeDb, new FixedClock(noon3)).CloseCashDayAsync(
                context,
                new BlindCashCloseRequest(day3.ToString("yyyy-MM-dd"), 0m, 0m, 0m, null),
                noon3,
                "Fechado",
                default
            );
            await pauseClose.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var payTask = new ClinicRepository(
                payDb,
                new FixedClock(noon3)
            ).AddCashMovementWithIdempotencyAsync(
                context,
                CashMovement.Create(
                    fixture.ClinicId,
                    CashMovementType.Income,
                    PaymentMethod.Cash,
                    55m,
                    "Pagamento concorrente após fecho",
                    context.ActorId,
                    noon3,
                    appt3.Id,
                    appt3.PatientId
                ),
                default
            );
            try
            {
                await Task.Delay(200);
                Assert.False(payTask.IsCompleted);
            }
            finally
            {
                pauseClose.Continue.TrySetResult();
            }

            var (closure, _) = await closeTask;
            var paid = await payTask;
            Assert.Equal(0m, closure.ExpectedCash);
            Assert.Equal(nextDay3, paid.Movement.CashDate);
            Assert.Equal(
                $"Caixa de hoje já fechada: pagamento registado na caixa de amanhã, {nextDay3.ToString("dd/MM", System.Globalization.CultureInfo.InvariantCulture)}.",
                paid.Movement.Notice
            );
            await using var verifyDb = AppDb();
            Assert.True(
                await verifyDb
                    .Appointments.Where(x => x.Id == appt3.Id)
                    .Select(x => x.PaymentRecorded)
                    .SingleAsync()
            );
            var verifyRepo = new ClinicRepository(verifyDb, new FixedClock(noon3));
            var (d3From, d3To) = CashRegisterCalculator.DayWindowUtc(day3, tz);
            var (n3From, n3To) = CashRegisterCalculator.DayWindowUtc(nextDay3, tz);
            Assert.DoesNotContain(
                await verifyRepo.ListCashMovementsAsync(fixture.ClinicId, day3, d3From, d3To, default),
                x => x.Id == paid.Movement.Id
            );
            Assert.Contains(
                await verifyRepo.ListCashMovementsAsync(fixture.ClinicId, nextDay3, n3From, n3To, default),
                x => x.Id == paid.Movement.Id
            );
        }
    }

    // Finding 3a & 3b: XD sync lease serialization, XdContactState version token, and GDPR erasure guard + trigger.
    [PostgresFact]
    public async Task Xd_sync_lease_contact_version_and_erasure_reimport_guard_hold_under_concurrency()
    {
        await using var setup = AppDb();
        var orgId = await setup
            .ClinicOrganizations.Where(x => x.ClinicId == fixture.ClinicId)
            .Select(x => x.OrganizationId)
            .SingleAsync();
        var connId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var clock = new FixedClock(now);

        await using var dbA = AppDb();
        await using var dbB = AppDb();
        var repoA = new XdCustomerLinkRepository(dbA, clock);
        var repoB = new XdCustomerLinkRepository(dbB, clock);

        var acquired = await Task.WhenAll(
            repoA.TryAcquireXdSyncLeaseAsync(orgId, connId, "worker-a", TimeSpan.FromMinutes(5), default),
            repoB.TryAcquireXdSyncLeaseAsync(orgId, connId, "worker-b", TimeSpan.FromMinutes(5), default)
        );
        Assert.Single(acquired, x => x);
        Assert.Single(acquired, x => !x);

        var holder = acquired[0] ? "worker-a" : "worker-b";
        await repoA.ReleaseXdSyncLeaseAsync(orgId, connId, holder, default);
        Assert.True(
            await repoB.TryAcquireXdSyncLeaseAsync(
                orgId,
                connId,
                "worker-c",
                TimeSpan.FromMinutes(5),
                default
            )
        );
        await repoB.ReleaseXdSyncLeaseAsync(orgId, connId, "worker-c", default);

        // Anonymizing a linked patient prevents concurrent batch reimport and blocks direct link via DB trigger.
        var customerId = Random.Shared.Next(100000, 900000);
        var patient = new Patient(orgId, "Titular RGPD", now, "rgpd@example.com", "912000111");
        var reference = new ExternalCustomerReference(
            fixture.ClinicId,
            patient.Id,
            connId,
            customerId,
            $"K{customerId}",
            now
        );
        setup.Patients.Add(patient);
        setup.CustomerReferences.Add(reference);
        await setup.SaveChangesAsync();

        var comms = new Mock<ICommunicationPrivacyService>();
        comms
            .Setup(x => x.ErasePatientMessagesAsync(orgId, patient.Id, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var prefs = new Mock<IRecipientPreferencesService>();
        prefs
            .Setup(x =>
                x.WithdrawAllAsync(orgId, patient.Id, It.IsAny<string>(), It.IsAny<CancellationToken>())
            )
            .Returns(Task.CompletedTask);
        var pause = new PauseSave();
        await using var anonDb = AppDb(pause);
        await using var importDb = AppDb();
        var context = new ClinicContext(fixture.ClinicId, "gdpr-race");

        var anonTask = Record.ExceptionAsync(() =>
            new PatientPrivacyRepository(anonDb, clock, comms.Object, prefs.Object).AnonymizeAsync(
                context,
                orgId,
                patient.Id,
                patient.Version,
                default
            )
        );
        await pause.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var duplicate = new Patient(orgId, "Titular RGPD Reimportado", now);
        var duplicateRef = new ExternalCustomerReference(
            fixture.ClinicId,
            duplicate.Id,
            connId,
            customerId,
            $"K{customerId}",
            now
        );
        var importTask = Record.ExceptionAsync(() =>
            new XdCustomerLinkRepository(importDb, clock).AddPatientsBatchAsync(
                [(duplicate, duplicateRef)],
                "xd-sync",
                default
            )
        );

        try
        {
            await Task.Delay(200);
            Assert.False(importTask.IsCompleted);
        }
        finally
        {
            pause.Continue.TrySetResult();
            await Task.WhenAll(anonTask, importTask).WaitAsync(TimeSpan.FromSeconds(10));
        }

        Assert.Null(await anonTask);
        Assert.Null(await importTask);
        await using var verify = AppDb();
        Assert.False(
            await verify.CustomerReferences.AnyAsync(x =>
                x.ConnectionId == connId && x.CustomerId == customerId
            )
        );

        // Database trigger backstop: even raw EF insert for an erased XD customer is refused.
        var bypassPatient = new Patient(orgId, "Trigger Check", now);
        verify.Patients.Add(bypassPatient);
        verify.CustomerReferences.Add(
            new ExternalCustomerReference(
                fixture.ClinicId,
                bypassPatient.Id,
                connId,
                customerId,
                $"K{customerId}-2",
                now
            )
        );
        var dbErr = await Assert.ThrowsAsync<DbUpdateException>(() => verify.SaveChangesAsync());
        var pg = Assert.IsType<PostgresException>(dbErr.InnerException);
        Assert.Equal("23514", pg.SqlState);
        Assert.Equal("customer_reference_not_erased", pg.ConstraintName);

        // XdContactState version race in PostgreSQL: SaveXdContactStatesAsync vs ResolveXdContactIssueAsync.
        var contactCustomerId = Random.Shared.Next(100000, 900000);
        var contactPatient = new Patient(orgId, "Contacto Versão", now, "v@example.com", "912000222");
        var contactRef = new ExternalCustomerReference(
            fixture.ClinicId,
            contactPatient.Id,
            connId,
            contactCustomerId,
            $"KC{contactCustomerId}",
            now
        );
        var contactState = new XdContactState(fixture.ClinicId, contactRef.Id, XdContactField.Phone);
        contactState.Reconcile("912000222", "912000222", "s0", false);
        contactState.Reconcile("912000333", "912000444", "s1", false);
        Assert.Equal(XdContactIssue.Conflict, contactState.Issue);
        await using (var stateSetup = AppDb())
        {
            stateSetup.Patients.Add(contactPatient);
            stateSetup.CustomerReferences.Add(contactRef);
            stateSetup.XdContactStates.Add(contactState);
            await stateSetup.SaveChangesAsync();
        }

        var initialStateVersion = contactState.Version;

        // Snapshot loaded by a concurrent XD sync pass before reception resolves the issue.
        XdContactState syncSnapshot;
        await using (var snapDb = AppDb())
        {
            syncSnapshot = await snapDb
                .XdContactStates.AsNoTracking()
                .SingleAsync(x => x.Id == contactState.Id);
            syncSnapshot.AcceptVersion();
        }

        // Two concurrent ResolveXdContactIssueAsync calls with the same version: exactly one wins, other gets 412.
        var resolvePause = new PauseSave();
        await using (var resolveDb1 = AppDb(resolvePause))
        await using (var resolveDb2 = AppDb())
        {
            var r1 = Record.ExceptionAsync(() =>
                new XdCustomerLinkRepository(resolveDb1, clock).ResolveXdContactIssueAsync(
                    context,
                    contactState.Id,
                    true,
                    initialStateVersion,
                    default
                )
            );
            await resolvePause.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var r2 = Record.ExceptionAsync(() =>
                new XdCustomerLinkRepository(resolveDb2, clock).ResolveXdContactIssueAsync(
                    context,
                    contactState.Id,
                    false,
                    initialStateVersion,
                    default
                )
            );
            resolvePause.Continue.TrySetResult();
            await Task.WhenAll(r1, r2).WaitAsync(TimeSpan.FromSeconds(10));
            var resolveResults = new[] { await r1, await r2 };
            Assert.Single(resolveResults, x => x is null);
            Assert.Single(resolveResults, x => x is StaleVersionException);
        }

        // Stale SaveXdContactStatesAsync using the pre-resolution ExpectedVersion must throw StaleVersionException.
        syncSnapshot.Reconcile("912000333", "912000555", "s2", false);
        await using (var staleSaveDb = AppDb())
        {
            await Assert.ThrowsAsync<StaleVersionException>(() =>
                new XdCustomerLinkRepository(staleSaveDb, clock).SaveXdContactStatesAsync(
                    [syncSnapshot],
                    default
                )
            );
        }

        await using (var stateCheck = AppDb())
        {
            var persisted = await stateCheck
                .XdContactStates.AsNoTracking()
                .SingleAsync(x => x.Id == contactState.Id);
            Assert.Equal(XdContactIssue.None, persisted.Issue);
            Assert.Equal(initialStateVersion + 1, persisted.Version);
        }
    }

    // Article catalogue changes share one lock.
    [PostgresFact]
    public async Task AddArticle_and_DeactivateFamily_are_serialized()
    {
        var context = new ClinicContext(fixture.ClinicId, "catalog-locks");
        await using var setup = AppDb();
        var family = await new SalesRepository(setup, TimeProvider.System).AddFamilyAsync(
            context,
            new CreateArticleFamily($"Família {Guid.NewGuid():N}"[..30]),
            default
        );

        var pauseFamily = new PauseSave();
        await using var famDb = AppDb(pauseFamily);
        await using var artDb = AppDb();
        var deactivateFam = Record.ExceptionAsync(() =>
            new SalesRepository(famDb, TimeProvider.System).DeactivateFamilyAsync(context, family.Id, default)
        );
        await pauseFamily.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var addArt = Record.ExceptionAsync(() =>
            new SalesRepository(artDb, TimeProvider.System).AddArticleAsync(
                context,
                new CreateArticle("Artigo Corrida", 10m, 23m, ArticleKind.Product, family.Id),
                default
            )
        );
        try
        {
            await Task.Delay(200);
            Assert.False(addArt.IsCompleted);
        }
        finally
        {
            pauseFamily.Continue.TrySetResult();
            await Task.WhenAll(deactivateFam, addArt).WaitAsync(TimeSpan.FromSeconds(10));
        }

        Assert.Null(await deactivateFam);
        Assert.IsType<NotFoundException>(await addArt);
    }

    // Finding 4 & 6: Admin.Core subscription_modules NULLS NOT DISTINCT + Integration uniqueness.
    [PostgresFact]
    public async Task Admin_subscription_modules_and_integrations_enforce_uniqueness_under_concurrency()
    {
        // Own company, establishment and subscription: the shared database holds none by default.
        var now = DateTimeOffset.UtcNow;
        var organization = new Organization(Guid.NewGuid(), "Unicidade Admin", null, null, now);
        var orgId = organization.Id;
        var estId = Guid.NewGuid();
        var subscription = new Subscription(
            Guid.NewGuid(),
            orgId,
            SubscriptionStatus.Active,
            now.AddDays(-1),
            now.AddDays(30)
        );
        var subId = subscription.Id;
        await using (var setup = AdminDb())
        {
            setup.AddRange(
                organization,
                new Establishment(estId, orgId, "Gabinete", "Europe/Lisbon", now),
                subscription,
                new SubscriptionModule(Guid.NewGuid(), subId, "Core", ModuleScope.Organization, null, now)
            );
            await setup.SaveChangesAsync();
        }

        var modPause = new PauseSave();
        await using var db1 = AdminDb(modPause);
        await using var db2 = AdminDb();
        var repository1 = new AdminRepository(db1);
        var repository2 = new AdminRepository(db2);
        var svc1 = new SubscriptionAdminService(repository1, repository1, repository1, TimeProvider.System);
        var svc2 = new SubscriptionAdminService(repository2, repository2, repository2, TimeProvider.System);

        var assign1 = svc1.AssignModuleAsync(
            "actor",
            orgId,
            new AssignModuleRequest("Communications"),
            default
        );
        await modPause.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var assign2 = svc2.AssignModuleAsync(
            "actor",
            orgId,
            new AssignModuleRequest("Communications"),
            default
        );
        try
        {
            await Task.Delay(200);
            Assert.False(assign2.IsCompleted);
        }
        finally
        {
            modPause.Continue.TrySetResult();
            await Task.WhenAll(assign1, assign2).WaitAsync(TimeSpan.FromSeconds(10));
        }

        await using var verify = AdminDb();
        var commRows = await verify
            .SubscriptionModules.AsNoTracking()
            .CountAsync(x =>
                x.SubscriptionId == subId && x.ModuleCode == "Communications" && x.EstablishmentId == null
            );
        Assert.Equal(1, commRows);

        // Concurrent uSendit creation: only one active uSendit connection may exist per organization.
        var protector = new IntegrationSecretProtection(DataProtectionProvider.Create("GabineteFlow.Tests"));
        var uPause = new PauseSave();
        await using var u1 = AdminDb(uPause);
        await using var u2 = AdminDb();
        var repositoryU1 = new AdminRepository(u1);
        var repositoryU2 = new AdminRepository(u2);
        var int1 = new IntegrationAdminService(
            repositoryU1,
            repositoryU1,
            repositoryU1,
            repositoryU1,
            repositoryU1,
            TimeProvider.System,
            null,
            protector
        );
        var int2 = new IntegrationAdminService(
            repositoryU2,
            repositoryU2,
            repositoryU2,
            repositoryU2,
            repositoryU2,
            TimeProvider.System,
            null,
            protector
        );
        var uReq = new ConfigureUSenditIntegrationRequest(
            "SMS",
            "user",
            "secret",
            "Clinica",
            "Sandbox",
            1m,
            4m,
            200,
            1000
        );
        var uTask1 = Record.ExceptionAsync(() =>
            int1.ConfigureUSenditIntegrationAsync("actor", orgId, null, uReq, default)
        );
        await uPause.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var uTask2 = Record.ExceptionAsync(() =>
            int2.ConfigureUSenditIntegrationAsync("actor", orgId, null, uReq, default)
        );
        try
        {
            await Task.Delay(200);
            Assert.False(uTask2.IsCompleted);
        }
        finally
        {
            uPause.Continue.TrySetResult();
            await Task.WhenAll(uTask1, uTask2).WaitAsync(TimeSpan.FromSeconds(10));
        }

        var uResults = new[] { await uTask1, await uTask2 };
        Assert.Single(uResults, x => x is null);
        Assert.Single(uResults, x => x is AdminConflictException);

        // Concurrent XD establishment assignment: one establishment maps to at most one XD integration.
        var xdPause = new PauseSave();
        await using var x1 = AdminDb(xdPause);
        await using var x2 = AdminDb();
        var repositoryX1 = new AdminRepository(x1);
        var repositoryX2 = new AdminRepository(x2);
        var xdSvc1 = new IntegrationAdminService(
            repositoryX1,
            repositoryX1,
            repositoryX1,
            repositoryX1,
            repositoryX1,
            TimeProvider.System,
            null,
            protector
        );
        var xdSvc2 = new IntegrationAdminService(
            repositoryX2,
            repositoryX2,
            repositoryX2,
            repositoryX2,
            repositoryX2,
            TimeProvider.System,
            null,
            protector
        );
        var xdReq1 = new ConfigureXdIntegrationRequest("XD 1", "127.0.0.1", 3308, "xd", "u", "p", 0);
        var xdReq2 = new ConfigureXdIntegrationRequest("XD 2", "127.0.0.1", 3308, "xd", "u", "p", 0);
        var xdTask1 = xdSvc1.ConfigureXdIntegrationAsync("actor", orgId, null, xdReq1, [estId], default);
        await xdPause.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var xdTask2 = xdSvc2.ConfigureXdIntegrationAsync("actor", orgId, null, xdReq2, [estId], default);
        try
        {
            await Task.Delay(200);
            Assert.False(xdTask2.IsCompleted);
        }
        finally
        {
            xdPause.Continue.TrySetResult();
            await Task.WhenAll(xdTask1, xdTask2).WaitAsync(TimeSpan.FromSeconds(10));
        }

        var mapped = await verify
            .EstablishmentIntegrations.AsNoTracking()
            .CountAsync(x => x.EstablishmentId == estId);
        Assert.Equal(1, mapped);
    }

    // P1: a closure date later than the clinic's local day is refused before anything is written,
    // while today, past days and reopening a stored future closure keep working.
    [PostgresFact]
    public async Task Future_closure_date_is_rejected_and_stored_future_closure_can_be_reopened()
    {
        var context = new ClinicContext(fixture.ClinicId, "cash-future-close");
        // Noon UTC is the same civil day in Europe/Lisbon (the fixture clinic's zone).
        var noon = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
        var today = new DateOnly(2026, 11, 30);
        var tomorrow = today.AddDays(1);
        var dayAfter = today.AddDays(2);

        await using var db = AppDb();
        var repo = new ClinicRepository(db, new FixedClock(noon));
        var auditsBefore = await db.AuditEntries.CountAsync(x =>
            x.ClinicId == fixture.ClinicId && x.Action == "CashClosure.Created"
        );

        var future = await Assert.ThrowsAsync<DomainException>(() =>
            repo.CloseCashDayAsync(
                context,
                new BlindCashCloseRequest(tomorrow.ToString("yyyy-MM-dd"), 0m, 0m, 0m, null),
                noon,
                "Fechado",
                default
            )
        );
        Assert.Equal("Não é possível fechar um dia futuro. Indique uma data até hoje.", future.Message);

        // The older save-a-given-closure path is guarded too.
        var bypass = await Assert.ThrowsAsync<DomainException>(() =>
            repo.AddCashClosureAsync(
                new CashClosure(
                    fixture.ClinicId,
                    dayAfter,
                    "admin",
                    noon,
                    0m,
                    0m,
                    0m,
                    0m,
                    0m,
                    0m,
                    "Exato",
                    null
                ),
                "admin",
                "Já fechado",
                default
            )
        );
        Assert.Equal("Não é possível fechar um dia futuro. Indique uma data até hoje.", bypass.Message);

        await using (var verify = AppDb())
        {
            Assert.False(
                await verify.CashClosures.AnyAsync(x =>
                    x.ClinicId == fixture.ClinicId && (x.Date == tomorrow || x.Date == dayAfter)
                )
            );
            Assert.Equal(
                auditsBefore,
                await verify.AuditEntries.CountAsync(x =>
                    x.ClinicId == fixture.ClinicId && x.Action == "CashClosure.Created"
                )
            );
        }

        // A closure stored before the fix (or by a repaired path) stays readable and reopenable.
        await using (var seed = AppDb())
        {
            seed.CashClosures.Add(
                new CashClosure(
                    fixture.ClinicId,
                    tomorrow,
                    "admin",
                    noon,
                    10m,
                    0m,
                    0m,
                    10m,
                    0m,
                    0m,
                    "Exato",
                    null
                )
            );
            await seed.SaveChangesAsync();
        }

        Assert.NotNull(await repo.GetOpenCashClosureAsync(fixture.ClinicId, tomorrow, default));
        await repo.ReopenCashClosureAsync(
            context,
            tomorrow,
            "Data introduzida errada",
            noon.AddMinutes(1),
            default
        );
        Assert.Null(await repo.GetOpenCashClosureAsync(fixture.ClinicId, tomorrow, default));

        // Today and past days keep closing normally.
        var (todayClosure, _) = await repo.CloseCashDayAsync(
            context,
            new BlindCashCloseRequest(today.ToString("yyyy-MM-dd"), 0m, 0m, 0m, null),
            noon,
            "Fechado",
            default
        );
        Assert.Equal(today, todayClosure.Date);
        await repo.CloseCashDayAsync(
            context,
            new BlindCashCloseRequest(today.AddDays(-1).ToString("yyyy-MM-dd"), 0m, 0m, 0m, null),
            noon,
            "Fechado",
            default
        );
    }
}
