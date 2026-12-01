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
public sealed class CashAndAdminConcurrencyTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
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

    private ApplicationDbContext AppDb(params IInterceptor[] interceptors) =>
        new(
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(fixture.Connection)
                .AddInterceptors(interceptors)
                .Options
        );

    private AdminDbContext AdminDb(params IInterceptor[] interceptors) =>
        new(
            new DbContextOptionsBuilder<AdminDbContext>()
                .UseNpgsql(fixture.Connection)
                .AddInterceptors(interceptors)
                .Options
        );

    private static DateOnly UniqueDay(int offset) => new DateOnly(2034, 1, 1).AddDays(offset);

    private sealed class FixedClock(DateTimeOffset instant) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => instant;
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
            new("Produto corrida", 25m, 23m, ArticleKind.Product),
            default
        );

        var pause = new PauseSave();
        await using var saleDb = AppDb(pause);
        await using var closeDb = AppDb();

        var saleRepo = new SalesRepository(saleDb, clock);
        var loaded = await saleRepo.LoadSaleItemsAsync(fixture.ClinicId, [new(article.Id, 1)], default);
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
            new(day.ToString("yyyy-MM-dd"), 25m, 0m, 0m, null),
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
            new(day.ToString("yyyy-MM-dd"), 15m, 0m, 0m, null),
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
            new(nextDay.ToString("yyyy-MM-dd"), 0m, 0m, 0m, null),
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
                new(day1.ToString("yyyy-MM-dd"), 0m, 0m, 0m, null),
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
                    appointmentId: appt1.Id,
                    patientId: appt1.PatientId,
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
                    appointmentId: appt1.Id,
                    patientId: appt1.PatientId,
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
                    appointmentId: appt2.Id,
                    patientId: appt2.PatientId
                ),
                default
            );
            await pausePay.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var closeTask = new ClinicRepository(closeDb, new FixedClock(noon2)).CloseCashDayAsync(
                context,
                new(day2.ToString("yyyy-MM-dd"), 40m, 0m, 0m, null),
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
                new(day3.ToString("yyyy-MM-dd"), 0m, 0m, 0m, null),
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
                    appointmentId: appt3.Id,
                    patientId: appt3.PatientId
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
        var repoA = new ClinicRepository(dbA, clock);
        var repoB = new ClinicRepository(dbB, clock);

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
            new ClinicRepository(importDb, clock).AddPatientsBatchAsync(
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
                new ClinicRepository(resolveDb1, clock).ResolveXdContactIssueAsync(
                    context,
                    contactState.Id,
                    useXd: true,
                    version: initialStateVersion,
                    default
                )
            );
            await resolvePause.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var r2 = Record.ExceptionAsync(() =>
                new ClinicRepository(resolveDb2, clock).ResolveXdContactIssueAsync(
                    context,
                    contactState.Id,
                    useXd: false,
                    version: initialStateVersion,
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
                new ClinicRepository(staleSaveDb, clock).SaveXdContactStatesAsync([syncSnapshot], default)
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
            new($"Família {Guid.NewGuid():N}"[..30]),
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
                new("Artigo Corrida", 10m, 23m, ArticleKind.Product, family.Id),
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
        var svc1 = new SubscriptionAdminService(new AdminRepository(db1), TimeProvider.System);
        var svc2 = new SubscriptionAdminService(new AdminRepository(db2), TimeProvider.System);

        var assign1 = svc1.AssignModuleAsync("actor", orgId, new("Communications"), default);
        await modPause.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var assign2 = svc2.AssignModuleAsync("actor", orgId, new("Communications"), default);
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
        var int1 = new IntegrationAdminService(new AdminRepository(u1), TimeProvider.System, null, protector);
        var int2 = new IntegrationAdminService(new AdminRepository(u2), TimeProvider.System, null, protector);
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
        var xdSvc1 = new IntegrationAdminService(
            new AdminRepository(x1),
            TimeProvider.System,
            null,
            protector
        );
        var xdSvc2 = new IntegrationAdminService(
            new AdminRepository(x2),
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
                new(tomorrow.ToString("yyyy-MM-dd"), 0m, 0m, 0m, null),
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
            new(today.ToString("yyyy-MM-dd"), 0m, 0m, 0m, null),
            noon,
            "Fechado",
            default
        );
        Assert.Equal(today, todayClosure.Date);
        await repo.CloseCashDayAsync(
            context,
            new(today.AddDays(-1).ToString("yyyy-MM-dd"), 0m, 0m, 0m, null),
            noon,
            "Fechado",
            default
        );
    }

    // P1: an Income payment for an online request still pending approval is refused inside the
    // atomic claim; approval, replay and cancelled requests keep their behaviour.
    [PostgresFact]
    public async Task Income_payment_for_pending_online_request_is_refused_then_accepted_after_approval()
    {
        var context = new ClinicContext(fixture.ClinicId, "cash-pending");
        var at = new DateTimeOffset(
            UniqueDay(Random.Shared.Next(2700, 2900)).ToDateTime(new TimeOnly(10, 0)),
            TimeSpan.Zero
        );
        var appt = await SeedAppointmentAsync(at, 30m, pendingApproval: true);
        var clock = new FixedClock(at);

        CashMovement Payment(Appointment a, string key) =>
            CashMovement.Create(
                fixture.ClinicId,
                CashMovementType.Income,
                PaymentMethod.Cash,
                a.ExpectedPrice,
                "Pagamento consulta",
                context.ActorId,
                at,
                appointmentId: a.Id,
                patientId: a.PatientId,
                idempotencyKey: key
            );

        await using var db = AppDb();
        var repo = new ClinicRepository(db, clock);
        var auditsBefore = await db.AuditEntries.CountAsync(x =>
            x.ClinicId == fixture.ClinicId && x.Action == "CashMovement.Created"
        );

        var key = $"pay-{Guid.NewGuid():N}";
        var pending = await Assert.ThrowsAsync<DomainException>(() =>
            repo.AddCashMovementWithIdempotencyAsync(context, Payment(appt, key), default)
        );
        Assert.Equal("Aceite primeiro o pedido online.", pending.Message);

        // Atomic refusal: no marker, no movement, no audit entry.
        Assert.False(
            await db.Appointments.Where(x => x.Id == appt.Id).Select(x => x.PaymentRecorded).SingleAsync()
        );
        Assert.False(await db.CashMovements.AnyAsync(x => x.AppointmentId == appt.Id));
        Assert.Equal(
            auditsBefore,
            await db.AuditEntries.CountAsync(x =>
                x.ClinicId == fixture.ClinicId && x.Action == "CashMovement.Created"
            )
        );

        // Two concurrent attempts while still pending both fail; the row lock cannot be claimed twice.
        await using var db2 = AppDb();
        await using var db3 = AppDb();
        var race = await Task.WhenAll(
            Record.ExceptionAsync(() =>
                repo.AddCashMovementWithIdempotencyAsync(context, Payment(appt, $"{key}-a"), default)
            ),
            Record.ExceptionAsync(() =>
                new ClinicRepository(db2, clock).AddCashMovementWithIdempotencyAsync(
                    context,
                    Payment(appt, $"{key}-b"),
                    default
                )
            ),
            Record.ExceptionAsync(() =>
                new ClinicRepository(db3, clock).AddCashMovementWithIdempotencyAsync(
                    context,
                    Payment(appt, $"{key}-c"),
                    default
                )
            )
        );
        Assert.All(race, x => Assert.IsType<DomainException>(x));
        Assert.False(
            await db.Appointments.Where(x => x.Id == appt.Id).Select(x => x.PaymentRecorded).SingleAsync()
        );

        // Once reception approves the request, the same Idempotency-Key is not burned: it pays.
        await using (var approveDb = AppDb())
        {
            var tracked = await approveDb.Appointments.SingleAsync(x => x.Id == appt.Id);
            tracked.ApproveOnlineRequest();
            await approveDb.SaveChangesAsync();
        }
        var paid = await repo.AddCashMovementWithIdempotencyAsync(context, Payment(appt, key), default);
        Assert.False(paid.Replayed);
        var replay = await repo.AddCashMovementWithIdempotencyAsync(context, Payment(appt, key), default);
        Assert.True(replay.Replayed);
        Assert.Equal(paid.Movement.Id, replay.Movement.Id);
        Assert.True(
            await db.Appointments.Where(x => x.Id == appt.Id).Select(x => x.PaymentRecorded).SingleAsync()
        );

        // A declined (cancelled) request keeps the pre-existing conflict message, not the pending one.
        var declinedAt = at.AddDays(1);
        var declined = await SeedAppointmentAsync(declinedAt, 30m, pendingApproval: true);
        await using (var cancelDb = AppDb())
        {
            var tracked = await cancelDb.Appointments.SingleAsync(x => x.Id == declined.Id);
            tracked.Transition(AppointmentStatus.Cancelled, declinedAt);
            await cancelDb.SaveChangesAsync();
        }
        var cancelled = await Assert.ThrowsAsync<ConflictException>(() =>
            repo.AddCashMovementWithIdempotencyAsync(
                context,
                Payment(declined, $"pay-{Guid.NewGuid():N}"),
                default
            )
        );
        Assert.Equal(
            "Esta marcação já tem um pagamento registado. Atualize para consultar ou reimprimir o talão.",
            cancelled.Message
        );
    }

    // P1: the payment validates patient A, then waits on the row while an approval links patient B.
    [PostgresFact]
    public async Task Payment_waiting_for_a_patient_change_is_refused_without_moving_money()
    {
        var context = new ClinicContext(fixture.ClinicId, "cash-patient-race");
        var at = new DateTimeOffset(
            UniqueDay(Random.Shared.Next(3000, 3200)).ToDateTime(new TimeOnly(10, 0)),
            TimeSpan.Zero
        );
        var appointment = await SeedAppointmentAsync(at, 30m, pendingApproval: false);
        var other = await SeedAppointmentAsync(at.AddHours(3), 30m, pendingApproval: false);

        await using var approval = AppDb();
        await using var transaction = await approval.Database.BeginTransactionAsync();
        await approval
            .Appointments.Where(x => x.Id == appointment.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.PatientId, other.PatientId));

        await using var db = AppDb();
        var payment = Record.ExceptionAsync(() =>
            new ClinicRepository(db, new FixedClock(at)).AddCashMovementWithIdempotencyAsync(
                context,
                PaymentOf(appointment, at, context.ActorId),
                default
            )
        );
        // The claim must really be waiting for the uncommitted row, otherwise the race is not exercised.
        await using var monitor = AppDb();
        var waiting = false;
        for (var i = 0; i < 100 && !waiting; i++)
        {
            await Task.Delay(50);
            waiting = await monitor
                .Database.SqlQuery<bool>(
                    $"SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock' AND query LIKE '%PaymentRecorded%') AS \"Value\""
                )
                .SingleAsync();
        }
        Assert.True(waiting);
        await transaction.CommitAsync();

        var conflict = Assert.IsType<ConflictException>(await payment);
        Assert.Contains("alterada entretanto", conflict.Message);
        await using var verify = AppDb();
        Assert.False(
            await verify
                .Appointments.Where(x => x.Id == appointment.Id)
                .Select(x => x.PaymentRecorded)
                .SingleAsync()
        );
        Assert.False(await verify.CashMovements.AnyAsync(x => x.AppointmentId == appointment.Id));
    }

    [PostgresFact]
    public async Task Request_paid_while_pending_by_an_older_version_keeps_the_paid_conflict()
    {
        var context = new ClinicContext(fixture.ClinicId, "cash-legacy-pending");
        var at = new DateTimeOffset(
            UniqueDay(Random.Shared.Next(3300, 3500)).ToDateTime(new TimeOnly(10, 0)),
            TimeSpan.Zero
        );
        var appointment = await SeedAppointmentAsync(at, 30m, pendingApproval: true);
        await using var db = AppDb();
        await db
            .Appointments.Where(x => x.Id == appointment.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.PaymentRecorded, true));

        var conflict = await Assert.ThrowsAsync<ConflictException>(() =>
            new ClinicRepository(db, new FixedClock(at)).AddCashMovementWithIdempotencyAsync(
                context,
                PaymentOf(appointment, at, context.ActorId),
                default
            )
        );
        Assert.Contains("já tem um pagamento registado", conflict.Message);
    }

    private CashMovement PaymentOf(Appointment appointment, DateTimeOffset at, string actor) =>
        CashMovement.Create(
            fixture.ClinicId,
            CashMovementType.Income,
            PaymentMethod.Cash,
            appointment.ExpectedPrice,
            "Pagamento consulta",
            actor,
            at,
            appointmentId: appointment.Id,
            patientId: appointment.PatientId,
            idempotencyKey: $"pay-{Guid.NewGuid():N}"
        );

    private async Task<Appointment> SeedAppointmentAsync(
        DateTimeOffset at,
        decimal price,
        bool pendingApproval
    )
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
        if (pendingApproval)
            appointment.MarkOnlineRequest(at);
        setup.AddRange(patient, service, practitioner, appointment);
        await setup.SaveChangesAsync();
        return appointment;
    }
}
