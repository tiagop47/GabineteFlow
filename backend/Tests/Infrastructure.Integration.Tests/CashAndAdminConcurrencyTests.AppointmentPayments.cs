using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed partial class CashAndAdminConcurrencyTests
{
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
    }

    [PostgresTheory]
    [InlineData(false, "Esta marcação foi cancelada e não pode receber pagamento.")]
    [InlineData(
        true,
        "Esta marcação já tem um pagamento registado. Atualize para consultar ou reimprimir o talão."
    )]
    public async Task Cash_payment_for_cancelled_appointment_reports_whether_it_was_paid(
        bool alreadyPaid,
        string expectedMessage
    )
    {
        var context = new ClinicContext(fixture.ClinicId, "cash-cancelled");
        var clock = new FixedClock(new DateTimeOffset(2044, 8, 1, 10, 0, 0, TimeSpan.Zero));
        var at = clock.GetUtcNow();
        var appointment = await SeedAppointmentAsync(at, 30m, pendingApproval: !alreadyPaid);
        await using var db = AppDb();
        var repo = new ClinicRepository(db, clock);
        if (alreadyPaid)
            await repo.AddCashMovementWithIdempotencyAsync(
                context,
                PaymentOf(appointment, at, context.ActorId),
                default
            );

        await repo.UpdateAppointmentAsync(
            context,
            appointment.Id,
            alreadyPaid ? appointment.Version + 1 : appointment.Version,
            a => a.Transition(AppointmentStatus.Cancelled, at),
            "Appointment.Cancelled",
            default
        );
        var attempted = PaymentOf(appointment, at, context.ActorId);
        var cancelled = await Assert.ThrowsAsync<ConflictException>(() =>
            repo.AddCashMovementWithIdempotencyAsync(context, attempted, default)
        );
        Assert.Equal(expectedMessage, cancelled.Message);
        Assert.Equal(
            alreadyPaid,
            await db
                .Appointments.Where(x => x.Id == appointment.Id)
                .Select(x => x.PaymentRecorded)
                .SingleAsync()
        );
        Assert.Equal(
            alreadyPaid ? 1 : 0,
            await db.CashMovements.CountAsync(x => x.AppointmentId == appointment.Id)
        );
        Assert.False(
            await db.AuditEntries.AnyAsync(x =>
                x.ResourceId == attempted.Id && x.Action == "CashMovement.Created"
            )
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

    [PostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cash_retry_across_local_midnight_checks_the_winning_payments_payload(
        bool differentPayload
    )
    {
        var context = new ClinicContext(fixture.ClinicId, "cash-midnight");
        var beforeMidnight = new FixedClock(new DateTimeOffset(2044, 7, 1, 22, 59, 0, TimeSpan.Zero));
        var afterMidnight = new FixedClock(beforeMidnight.GetUtcNow().AddMinutes(2));
        var key = $"pay-{Guid.NewGuid():N}";
        var appointment = await SeedAppointmentAsync(beforeMidnight.GetUtcNow(), 30m, pendingApproval: false);
        var firstRequest = PaymentOf(appointment, beforeMidnight.GetUtcNow(), context.ActorId, key);
        var retryRequest = PaymentOf(
            appointment,
            afterMidnight.GetUtcNow(),
            context.ActorId,
            key,
            differentPayload ? "Descrição diferente" : firstRequest.Description
        );

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        var pause = new PauseSave();
        await using var winnerDb = AppDb(pause);
        await using var retryDb = AppDb();
        await using var monitor = AppDb();
        await winnerDb.Database.OpenConnectionAsync(ct);
        await retryDb.Database.OpenConnectionAsync(ct);
        var winnerPid = ((NpgsqlConnection)winnerDb.Database.GetDbConnection()).ProcessID;
        var retryPid = ((NpgsqlConnection)retryDb.Database.GetDbConnection()).ProcessID;

        var first = new ClinicRepository(winnerDb, beforeMidnight).AddCashMovementWithIdempotencyAsync(
            context,
            firstRequest,
            ct
        );
        Task<CreatedCashMovement> retry;
        try
        {
            await pause.Reached.Task.WaitAsync(ct);
            retry = new ClinicRepository(retryDb, afterMidnight).AddCashMovementWithIdempotencyAsync(
                context,
                retryRequest,
                ct
            );
            // The first request holds the patient lock and the appointment row. The retry must wait on one of
            // them across cash days instead of creating a second movement.
            while (
                !await monitor
                    .Database.SqlQuery<bool>(
                        $"SELECT {winnerPid} = ANY (pg_blocking_pids({retryPid})) AND EXISTS (SELECT 1 FROM pg_stat_activity WHERE pid = {retryPid} AND (query LIKE 'UPDATE%Appointments%' OR query LIKE '%pg_advisory_xact_lock%')) AS \"Value\""
                    )
                    .SingleAsync(ct)
            )
            {
                Assert.False(retry.IsCompleted);
                await Task.Delay(20, ct);
            }
        }
        finally
        {
            pause.Continue.TrySetResult();
        }

        var created = await first;
        Assert.False(created.Replayed);
        Assert.Equal(new DateOnly(2044, 7, 1), created.Movement.CashDate);
        Assert.Equal(new DateOnly(2044, 7, 2), retryRequest.CashDate);
        if (differentPayload)
        {
            var conflict = await Assert.ThrowsAsync<ConflictException>(() => retry);
            Assert.Equal("Idempotency-Key já usada com dados diferentes.", conflict.Message);
        }
        else
        {
            var replay = await retry;
            Assert.True(replay.Replayed);
            Assert.Equal(created.Movement, replay.Movement);
        }
        Assert.Equal(
            created.Movement.Id,
            await monitor
                .CashMovements.Where(x => x.AppointmentId == appointment.Id)
                .Select(x => x.Id)
                .SingleAsync(ct)
        );
        Assert.Single(
            await monitor
                .AuditEntries.Where(x =>
                    x.ResourceId == created.Movement.Id && x.Action == "CashMovement.Created"
                )
                .ToListAsync(ct)
        );
    }

    private CashMovement PaymentOf(
        Appointment appointment,
        DateTimeOffset at,
        string actor,
        string? key = null,
        string description = "Pagamento consulta"
    ) =>
        CashMovement.Create(
            fixture.ClinicId,
            CashMovementType.Income,
            PaymentMethod.Cash,
            appointment.ExpectedPrice,
            description,
            actor,
            at,
            appointmentId: appointment.Id,
            patientId: appointment.PatientId,
            idempotencyKey: key ?? $"pay-{Guid.NewGuid():N}"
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
