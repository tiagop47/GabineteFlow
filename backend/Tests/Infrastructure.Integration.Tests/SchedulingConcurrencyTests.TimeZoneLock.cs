using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Repositories;
using GabineteFlow.Scheduling.Availability;
using GabineteFlow.Scheduling.Services;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed partial class SchedulingConcurrencyTests
{
    // The shared fixture clinic accumulates schedules and bookings; the zone-change guard needs a clean one.
    private async Task<(Guid ClinicId, Guid OrganizationId)> CreateIsolatedClinicAsync(string tag)
    {
        var organizationId = await OrganizationIdAsync();
        var clinicId = Guid.NewGuid();
        await using var db = Database();
        db.Clinics.Add(new Clinic(clinicId, $"Gabinete {tag}", "Europe/Lisbon"));
        db.ClinicOrganizations.Add(new ClinicOrganization(clinicId, organizationId));
        await db.SaveChangesAsync();
        return (clinicId, organizationId);
    }

    [PostgresFact]
    public async Task First_availability_waits_for_a_concurrent_time_zone_change_and_stores_the_new_zone()
    {
        var (clinicId, _) = await CreateIsolatedClinicAsync("tz-lock");
        var practitionerId = await FixtureStaffProvisioning.PractitionerAsync(
            fixture,
            "Prof tz-lock",
            clinicId
        );
        var context = new ClinicContext(clinicId, "reception");
        string name;
        int version;
        await using (var read = Database())
        {
            var clinic = await read.Clinics.AsNoTracking().SingleAsync(x => x.Id == clinicId);
            name = clinic.Name;
            version = clinic.Version;
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        var pause = new PauseSave();
        await using var zoneDb = Database(pause);
        await using var availDb = Database();
        await using var monitor = Database();
        await zoneDb.Database.OpenConnectionAsync(ct);
        await availDb.Database.OpenConnectionAsync(ct);
        var zonePid = ((NpgsqlConnection)zoneDb.Database.GetDbConnection()).ProcessID;
        var availPid = ((NpgsqlConnection)availDb.Database.GetDbConnection()).ProcessID;

        // The zone change holds clinic-schedule and the clinic row lock, uncommitted, at SaveChanges.
        var zoneChange = Record.ExceptionAsync(() =>
            new ClinicRepository(zoneDb, TimeProvider.System).UpdateWorkspaceAsync(
                context,
                new UpdateWorkspace(name, "Atlantic/Azores", name, "Europe/Lisbon", Version: version),
                ct
            )
        );
        await pause.Reached.Task.WaitAsync(ct);

        var save = new AvailabilityRepository(availDb, TimeProvider.System).UpdateAsync(
            context,
            practitionerId,
            new AvailabilityDefinition(true, [new WeeklyWindow(1, 8 * 60, 18 * 60)], [], 0),
            ct
        );
        try
        {
            await WaitForBlockingBackendAsync(monitor, availPid, zonePid, save, ct);
        }
        finally
        {
            pause.Continue.TrySetResult();
        }

        Assert.Null(await zoneChange.WaitAsync(ct));
        var view = await save.WaitAsync(ct);
        Assert.Equal("Atlantic/Azores", view.TimeZone);

        await using var check = Database();
        var schedule = await check
            .PractitionerAvailability.AsNoTracking()
            .SingleAsync(x => x.ClinicId == clinicId && x.PractitionerId == practitionerId);
        Assert.Equal("Atlantic/Azores", schedule.TimeZone);
        Assert.Equal(
            "Atlantic/Azores",
            await check.Clinics.Where(x => x.Id == clinicId).Select(x => x.TimeZone).SingleAsync()
        );
    }

    [PostgresFact]
    public async Task Public_booking_request_waits_for_the_clinic_schedule_lock_and_then_completes()
    {
        var (clinicId, _) = await CreateIsolatedClinicAsync("tz-online");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        await using var holderDb = Database();
        await using var requestDb = Database();
        await using var monitor = Database();
        await holderDb.Database.OpenConnectionAsync(ct);
        await requestDb.Database.OpenConnectionAsync(ct);
        var holderPid = ((NpgsqlConnection)holderDb.Database.GetDbConnection()).ProcessID;
        var requestPid = ((NpgsqlConnection)requestDb.Database.GetDbConnection()).ProcessID;

        // Stand-in for an in-flight zone change holding the shared clinic lock.
        await using var holdTransaction = await holderDb.Database.BeginTransactionAsync(ct);
        await AvailabilityRepository.LockClinicAsync(holderDb, clinicId, ct);

        var now = DateTimeOffset.UtcNow;
        var key = $"tz-online-{Guid.NewGuid():N}";
        var request = new OnlineBookingRepository(requestDb).ExecuteRequestAsync(
            clinicId,
            key,
            $"hash-{key}",
            now,
            () => Task.FromResult(key),
            _ =>
                Task.FromResult(
                    new OnlineBookingReceipt(
                        "REF",
                        now.AddDays(1),
                        now.AddDays(1).AddMinutes(30),
                        "Consulta",
                        "Ana"
                    )
                ),
            ct
        );
        try
        {
            await WaitForBlockingBackendAsync(monitor, requestPid, holderPid, request, ct);
        }
        finally
        {
            await holdTransaction.CommitAsync(ct);
        }

        Assert.Equal("REF", (await request.WaitAsync(ct)).Reference);
        await using var check = Database();
        Assert.True(
            await check.PublicBookingSubmissions.AnyAsync(x => x.ClinicId == clinicId && x.Key == key)
        );
    }

    [PostgresFact]
    public async Task Appointment_creation_waits_for_the_clinic_schedule_lock()
    {
        var (clinicId, organizationId) = await CreateIsolatedClinicAsync("tz-book");
        var context = new ClinicContext(clinicId, "reception");
        var practitionerId = await FixtureStaffProvisioning.PractitionerAsync(
            fixture,
            "Prof tz-book",
            clinicId
        );
        Guid serviceId;
        Guid patientId;
        await using (var setup = Database())
        {
            var clinic = new ClinicRepository(setup, TimeProvider.System);
            var service = new Service(clinicId, $"Serviço {Guid.NewGuid():N}"[..20], 30, 30);
            await clinic.AddServiceAsync(service, context.ActorId, default);
            serviceId = service.Id;
            var patient = new Patient(organizationId, "Paciente fuso", DateTimeOffset.UtcNow);
            setup.Patients.Add(patient);
            await setup.SaveChangesAsync();
            patientId = patient.Id;
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        await using var holderDb = Database();
        await using var bookDb = Database();
        await using var monitor = Database();
        await holderDb.Database.OpenConnectionAsync(ct);
        await bookDb.Database.OpenConnectionAsync(ct);
        var holderPid = ((NpgsqlConnection)holderDb.Database.GetDbConnection()).ProcessID;
        var bookPid = ((NpgsqlConnection)bookDb.Database.GetDbConnection()).ProcessID;

        // Stand-in for an in-flight zone change holding the shared clinic lock.
        await using var holdTransaction = await holderDb.Database.BeginTransactionAsync(ct);
        await AvailabilityRepository.LockClinicAsync(holderDb, clinicId, ct);

        var slot = new DateTimeOffset(2033, 4, 4, 10, 0, 0, TimeSpan.Zero);
        var book = Record.ExceptionAsync(() =>
            new AppointmentApplication(
                new ClinicRepository(bookDb, TimeProvider.System),
                TimeProvider.System
            ).ScheduleAsync(
                context,
                new ScheduleAppointment(patientId, serviceId, practitionerId, slot.ToString("O")),
                $"tz-book-{Guid.NewGuid():N}",
                ct
            )
        );
        try
        {
            await WaitForBlockingBackendAsync(monitor, bookPid, holderPid, book, ct);
        }
        finally
        {
            await holdTransaction.CommitAsync(ct);
        }

        Assert.Null(await book.WaitAsync(ct));
        await using var check = Database();
        Assert.True(
            await check.Appointments.AnyAsync(x =>
                x.ClinicId == clinicId
                && x.PatientId == patientId
                && x.StartsAt == slot
                && x.Status == GabineteFlow.Domain.Enums.AppointmentStatus.Scheduled
            )
        );
    }
}
