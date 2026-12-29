using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure.Repositories;
using GabineteFlow.Infrastructure.Services;
using GabineteFlow.Scheduling.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed partial class SchedulingConcurrencyTests
{
    [PostgresFact]
    public async Task Online_approval_retires_unused_provisional_patient_after_audit_retention()
    {
        var seed = await SeedBookableSetupAsync("retained-origin");
        var (appointmentId, provisionalId) = await SeedPendingRequestAsync(
            seed.ServiceId,
            seed.PractitionerId,
            seed.Slot,
            "retained-origin",
            patientCreatedAt: DateTimeOffset.UtcNow.AddDays(-2)
        );
        await using var db = Database();
        var existing = new Patient(seed.OrganizationId, "Cliente Existente", DateTimeOffset.UtcNow);
        db.Patients.Add(existing);
        await db.SaveChangesAsync();

        var creationAudit = db.AuditEntries.Where(x =>
            x.ClinicId == fixture.ClinicId
            && x.ResourceId == provisionalId
            && x.Action == "Patient.CreatedOnline"
        );
        Assert.True(await creationAudit.AnyAsync());
        using var retention = new DataRetentionService(
            fixture.Factory.Services.GetRequiredService<IServiceScopeFactory>(),
            new ConfigurationBuilder()
                .AddInMemoryCollection([new KeyValuePair<string, string?>("Retention:AuditDays", "1")])
                .Build(),
            TimeProvider.System,
            NullLogger<DataRetentionService>.Instance
        );
        await retention.RunOnceAsync(default);
        Assert.False(await creationAudit.AnyAsync());

        await new ClinicRepository(db, TimeProvider.System).ApproveOnlineAppointmentAsync(
            new ClinicContext(fixture.ClinicId, "reception"),
            appointmentId,
            1,
            existing.Id,
            default
        );

        var appointment = await db.Appointments.AsNoTracking().SingleAsync(x => x.Id == appointmentId);
        Assert.Equal(existing.Id, appointment.PatientId);
        Assert.False(appointment.PendingApproval);
        var provisional = await db.Patients.AsNoTracking().SingleAsync(x => x.Id == provisionalId);
        Assert.False(provisional.Active);
        Assert.True(provisional.CreatedOnline);
    }

    private sealed class SeedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private async Task<(Guid AppointmentId, Guid UnverifiedPatientId)> SeedPendingRequestAsync(
        Guid serviceId,
        Guid practitionerId,
        DateTimeOffset slot,
        string tag,
        string? portalOwnerId = null,
        DateTimeOffset? patientCreatedAt = null
    )
    {
        var context = new ClinicContext(fixture.ClinicId, OnlineBookingService.Actor);
        await using var db = Database();
        var settings = await db.OnlineBookingSettings.SingleOrDefaultAsync(x =>
            x.ClinicId == fixture.ClinicId
        );
        if (settings is null)
        {
            settings = new OnlineBookingSettings(fixture.ClinicId, $"sched-{fixture.ClinicId:N}"[..24]);
            db.OnlineBookingSettings.Add(settings);
        }
        var serviceIds = settings.ServiceIds.Append(serviceId).Distinct().ToList();
        settings.Update(
            true,
            settings.Slug,
            0,
            180,
            serviceIds,
            settings.Intro,
            settings.PrivacyNotice,
            settings.PreIntakeEnabled
        );
        await db.SaveChangesAsync();

        var patientId = await new OnlineBookingRepository(db).CreateUnverifiedPatientAsync(
            fixture.ClinicId,
            $"Online {tag}",
            "912345678",
            null,
            patientCreatedAt ?? DateTimeOffset.UtcNow,
            default
        );
        var seedClock = new SeedClock(slot.AddDays(-7));
        var app = new AppointmentApplication(new ClinicRepository(db, seedClock), seedClock);
        var created = await app.ScheduleAsync(
            context,
            new ScheduleAppointment(patientId, serviceId, practitionerId, slot.ToString("O")),
            $"seed-{tag}-{Guid.NewGuid():N}",
            default,
            true,
            portalOwnerId
        );
        return (created.Appointment.Id, patientId);
    }
}
