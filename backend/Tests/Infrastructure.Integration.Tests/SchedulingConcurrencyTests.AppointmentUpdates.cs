using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed partial class SchedulingConcurrencyTests
{
    [PostgresFact]
    public async Task Appointment_update_waits_for_the_patient_linked_by_concurrent_approval()
    {
        var seed = await SeedBookableSetupAsync("update-patient-lock");
        var (appointmentId, _) = await SeedPendingRequestAsync(
            seed.OrganizationId,
            seed.ServiceId,
            seed.PractitionerId,
            seed.Slot,
            "update-patient-lock"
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
            var update = new ClinicRepository(updateDb, TimeProvider.System).UpdateAppointmentAsync(
                context,
                appointmentId,
                2,
                appointment => appointment.Transition(AppointmentStatus.Confirmed, DateTimeOffset.UtcNow),
                "Appointment.Confirmed",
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
            var updated = await update;
            Assert.Equal(AppointmentStatus.Confirmed, updated.Status);
            Assert.Equal(patient.Id, updated.PatientId);
        }
        finally
        {
            pause.Continue.TrySetResult();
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
