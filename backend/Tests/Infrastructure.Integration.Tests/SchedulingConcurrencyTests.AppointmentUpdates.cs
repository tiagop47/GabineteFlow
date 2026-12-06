using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed partial class SchedulingConcurrencyTests
{
    [PostgresTheory]
    [InlineData("update")]
    [InlineData("propose")]
    [InlineData("accept")]
    [InlineData("decline")]
    public async Task Appointment_action_waits_for_the_patient_linked_by_concurrent_approval(string action)
    {
        const string owner = "portal-patient-lock";
        var seed = await SeedBookableSetupAsync($"{action}-patient-lock");
        var (appointmentId, _) = await SeedPendingRequestAsync(
            seed.OrganizationId,
            seed.ServiceId,
            seed.PractitionerId,
            seed.Slot,
            $"{action}-patient-lock",
            owner
        );
        var patient = new Patient(seed.OrganizationId, "Cliente da atualização", DateTimeOffset.UtcNow);
        await using var monitor = Database();
        monitor.Patients.Add(patient);
        await monitor.SaveChangesAsync();

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        var pause = new PauseSave();
        await using var approvalDb = Database(pause);
        await using var patientDb = Database();
        await using var updateDb = Database();
        await approvalDb.Database.OpenConnectionAsync(ct);
        await patientDb.Database.OpenConnectionAsync(ct);
        await updateDb.Database.OpenConnectionAsync(ct);
        var approvalPid = ((NpgsqlConnection)approvalDb.Database.GetDbConnection()).ProcessID;
        var patientPid = ((NpgsqlConnection)patientDb.Database.GetDbConnection()).ProcessID;
        var updatePid = ((NpgsqlConnection)updateDb.Database.GetDbConnection()).ProcessID;
        await using var patientTransaction = await patientDb.Database.BeginTransactionAsync(ct);

        var context = new ClinicContext(fixture.ClinicId, "reception");
        var approval = new ClinicRepository(approvalDb, TimeProvider.System).ApproveOnlineAppointmentAsync(
            context,
            appointmentId,
            1,
            patient.Id,
            ct
        );
        try
        {
            await pause.Reached.Task.WaitAsync(ct);
            var patientLock = patientDb.Database.AdvisoryLockAsync($"schedule-patient:{patient.Id}", ct);
            var update =
                action == "update"
                    ? new ClinicRepository(updateDb, TimeProvider.System).UpdateAppointmentAsync(
                        context,
                        appointmentId,
                        2,
                        appointment =>
                            appointment.Transition(AppointmentStatus.Confirmed, DateTimeOffset.UtcNow),
                        "Appointment.Confirmed",
                        ct
                    )
                    : AttemptProposalActionAsync(
                        action,
                        updateDb,
                        context,
                        appointmentId,
                        owner,
                        seed.OrganizationId,
                        seed.Slot,
                        ct
                    );
            await WaitForBlockingBackendAsync(monitor, patientPid, approvalPid, patientLock, ct);
            await WaitForBlockingBackendAsync(monitor, updatePid, approvalPid, update, ct);
            pause.Continue.TrySetResult();
            await approval;
            await patientLock;

            await WaitForBlockingBackendAsync(monitor, updatePid, patientPid, update, ct);
            var saved = await monitor.Appointments.AsNoTracking().SingleAsync(x => x.Id == appointmentId, ct);
            Assert.Equal(AppointmentStatus.Scheduled, saved.Status);
            Assert.Equal(patient.Id, saved.PatientId);

            await patientTransaction.CommitAsync(ct);
            await update;
            var final = await monitor.Appointments.AsNoTracking().SingleAsync(x => x.Id == appointmentId, ct);
            Assert.Equal(
                action == "update" ? AppointmentStatus.Confirmed : AppointmentStatus.Scheduled,
                final.Status
            );
            Assert.Equal(patient.Id, final.PatientId);
        }
        finally
        {
            pause.Continue.TrySetResult();
        }
    }

    private static async Task AttemptProposalActionAsync(
        string action,
        ApplicationDbContext db,
        ClinicContext context,
        Guid appointmentId,
        string owner,
        Guid organization,
        DateTimeOffset slot,
        CancellationToken ct
    )
    {
        var repository = new OnlineBookingRepository(db);
        var target = new PublicBookingTarget(context.ClinicId, organization);
        var now = DateTimeOffset.UtcNow;
        switch (action)
        {
            case "propose":
                await Assert.ThrowsAsync<ConflictException>(() =>
                    repository.ProposeAsync(context, appointmentId, 2, slot.AddHours(1), now, ct)
                );
                break;
            case "accept":
                await Assert.ThrowsAsync<NotFoundException>(() =>
                    repository.AcceptProposalAsync(
                        target,
                        owner,
                        appointmentId,
                        1,
                        now,
                        _ => Task.FromResult(false),
                        ct
                    )
                );
                break;
            case "decline":
                await Assert.ThrowsAsync<NotFoundException>(() =>
                    repository.DeclineProposalAsync(
                        target,
                        owner,
                        appointmentId,
                        1,
                        now,
                        _ => Task.FromResult(false),
                        ct
                    )
                );
                break;
        }
    }

    private static async Task WaitForBlockingBackendAsync(
        ApplicationDbContext monitor,
        int waitingPid,
        int blockingPid,
        Task operation,
        CancellationToken ct
    )
    {
        while (!operation.IsCompleted)
        {
            if (
                await monitor
                    .Database.SqlQuery<bool>(
                        $"SELECT {blockingPid} = ANY (pg_blocking_pids({waitingPid})) AS \"Value\""
                    )
                    .SingleAsync(ct)
            )
                return;
            await Task.Delay(20, ct);
        }
        Assert.Fail("The operation completed before waiting for the expected PostgreSQL lock.");
    }
}
