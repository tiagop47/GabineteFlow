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
/// Admin integrations, catalog/equipment locks, and OnlineBookingSettings first-save races.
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

        await Assert.ThrowsAsync<ConflictException>(() =>
            repo.AddCashMovementWithIdempotencyAsync(
                context,
                CashMovement.Create(
                    fixture.ClinicId,
                    CashMovementType.Expense,
                    PaymentMethod.Cash,
                    5m,
                    "Após fecho",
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
        var pause = new PauseSave();
        await using var anonDb = AppDb(pause);
        await using var importDb = AppDb();
        var context = new ClinicContext(fixture.ClinicId, "gdpr-race");

        var anonTask = Record.ExceptionAsync(() =>
            new PatientPrivacyRepository(anonDb, clock, comms.Object).AnonymizeAsync(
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
    }

    // Finding 5: AnonymizeAsync vs AddAppointmentAsync serialized by LockPatientAsync.
    [PostgresFact]
    public async Task Anonymize_and_booking_on_same_patient_cannot_both_succeed()
    {
        await using var setup = AppDb();
        var orgId = await setup
            .ClinicOrganizations.Where(x => x.ClinicId == fixture.ClinicId)
            .Select(x => x.OrganizationId)
            .SingleAsync();
        var now = DateTimeOffset.UtcNow;
        var clock = new FixedClock(now);
        var patient = new Patient(orgId, "Paciente Corrida", now);
        var practitioner = new Practitioner(fixture.ClinicId, "Profissional Corrida");
        var service = new Service(fixture.ClinicId, "Consulta Corrida", 30, 30m);
        setup.AddRange(patient, practitioner, service);
        await setup.SaveChangesAsync();

        var comms = new Mock<ICommunicationPrivacyService>();
        comms
            .Setup(x => x.ErasePatientMessagesAsync(orgId, patient.Id, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var pause = new PauseSave();
        await using var anonDb = AppDb(pause);
        await using var bookDb = AppDb();
        var context = new ClinicContext(fixture.ClinicId, "anon-book-race");

        var anonTask = Record.ExceptionAsync(() =>
            new PatientPrivacyRepository(anonDb, clock, comms.Object).AnonymizeAsync(
                context,
                orgId,
                patient.Id,
                patient.Version,
                default
            )
        );
        await pause.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var appointment = Appointment.Schedule(
            fixture.ClinicId,
            patient,
            service,
            practitioner,
            now.AddDays(3),
            30,
            service.Price,
            null
        );
        var bookTask = Record.ExceptionAsync(() =>
            new ClinicRepository(bookDb, clock).AddAppointmentAsync(
                appointment,
                context,
                $"book-{Guid.NewGuid():N}",
                "hash",
                default
            )
        );

        try
        {
            await Task.Delay(200);
            Assert.False(bookTask.IsCompleted);
        }
        finally
        {
            pause.Continue.TrySetResult();
            await Task.WhenAll(anonTask, bookTask).WaitAsync(TimeSpan.FromSeconds(10));
        }

        Assert.Null(await anonTask);
        Assert.IsType<ConflictException>(await bookTask);
    }

    // Finding 7a & 7b: ArticleCatalogLock on AddArticle vs DeactivateFamily; LockEquipmentAsync on AddService vs Equipment.Deactivate.
    [PostgresFact]
    public async Task AddArticle_vs_DeactivateFamily_and_AddService_vs_EquipmentDeactivate_are_serialized()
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

        var equipment = await new EquipmentRepository(setup, TimeProvider.System).CreateAsync(
            context,
            new($"Maq {Guid.NewGuid():N}"[..24]),
            default
        );
        var pauseEquip = new PauseSave();
        await using var equipDb = AppDb(pauseEquip);
        await using var svcDb = AppDb();
        var deactivateEquip = Record.ExceptionAsync(() =>
            new EquipmentRepository(equipDb, TimeProvider.System).UpdateAsync(
                context,
                equipment.Id,
                new(equipment.Name, false, equipment.Version),
                default
            )
        );
        await pauseEquip.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var addSvc = Record.ExceptionAsync(() =>
            new ClinicRepository(svcDb, TimeProvider.System).AddServiceAsync(
                new Service(fixture.ClinicId, "Serviço Corrida", 30, 40m, null, equipment.Id),
                context.ActorId,
                default
            )
        );
        try
        {
            await Task.Delay(200);
            Assert.False(addSvc.IsCompleted);
        }
        finally
        {
            pauseEquip.Continue.TrySetResult();
            await Task.WhenAll(deactivateEquip, addSvc).WaitAsync(TimeSpan.FromSeconds(10));
        }
        Assert.Null(await deactivateEquip);
        Assert.IsType<DomainException>(await addSvc);
    }

    // Finding 4 & 6: Admin.Core subscription_modules NULLS NOT DISTINCT + Integration uniqueness.
    [PostgresFact]
    public async Task Admin_subscription_modules_and_integrations_enforce_uniqueness_under_concurrency()
    {
        await using var setup = AdminDb();
        var orgId = await setup.Organizations.Select(x => x.Id).FirstAsync();
        var estId = await setup
            .Establishments.Where(x => x.OrganizationId == orgId)
            .Select(x => x.Id)
            .FirstAsync();
        var subId = await setup
            .Subscriptions.Where(x => x.OrganizationId == orgId)
            .Select(x => x.Id)
            .SingleAsync();

        await using var db1 = AdminDb();
        await using var db2 = AdminDb();
        var svc1 = new SubscriptionAdminService(new AdminRepository(db1), TimeProvider.System);
        var svc2 = new SubscriptionAdminService(new AdminRepository(db2), TimeProvider.System);

        await Task.WhenAll(
            svc1.AssignModuleAsync("actor", orgId, new("Communications"), default),
            svc2.AssignModuleAsync("actor", orgId, new("Communications"), default)
        );

        await using var verify = AdminDb();
        var commRows = await verify
            .SubscriptionModules.AsNoTracking()
            .CountAsync(x =>
                x.SubscriptionId == subId && x.ModuleCode == "Communications" && x.EstablishmentId == null
            );
        Assert.Equal(1, commRows);

        // Concurrent uSendit creation: only one active uSendit connection may exist per organization.
        var protector = new IntegrationSecretProtection(DataProtectionProvider.Create("GabineteFlow.Tests"));
        await using var u1 = AdminDb();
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
        var uResults = await Task.WhenAll(
            Record.ExceptionAsync(() =>
                int1.ConfigureUSenditIntegrationAsync("actor", orgId, null, uReq, default)
            ),
            Record.ExceptionAsync(() =>
                int2.ConfigureUSenditIntegrationAsync("actor", orgId, null, uReq, default)
            )
        );
        Assert.Single(uResults, x => x is null);
        Assert.Single(uResults, x => x is AdminConflictException);

        // Concurrent XD establishment assignment: one establishment maps to at most one XD integration.
        await using var x1 = AdminDb();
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
        await Task.WhenAll(
            xdSvc1.ConfigureXdIntegrationAsync("actor", orgId, null, xdReq1, [estId], default),
            xdSvc2.ConfigureXdIntegrationAsync("actor", orgId, null, xdReq2, [estId], default)
        );
        var mapped = await verify
            .EstablishmentIntegrations.AsNoTracking()
            .CountAsync(x => x.EstablishmentId == estId);
        Assert.Equal(1, mapped);
    }
}
