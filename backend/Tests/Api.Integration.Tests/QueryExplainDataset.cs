using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Infrastructure;
using GabineteFlow.Scheduling.Availability;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Api.Integration.Tests;

internal static class QueryExplainDataset
{
    internal static readonly DateTimeOffset Day = new(2026, 11, 23, 0, 0, 0, TimeSpan.Zero);
    internal static readonly DateTimeOffset Now = Day.AddHours(12);
    internal const string Slug = "query-explain";
    private const int Clinics = 5;
    private const int Professionals = 8;
    private const int Patients = 30_000;
    private const int Slots = 19;
    private const int HistoryWeeks = 104;
    private const int FutureWeeks = 2;

    private sealed record Resource(Practitioner Practitioner, Guid StaffId, Service Regular, Service Machine);

    internal static async Task<(Guid ServiceId, Guid PractitionerId, string Counts)> SeedAsync(
        PostgresFixture fixture
    )
    {
        // The fixture provisions the installation and staff. Generated history already includes its own outbox.
        await using var db = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(fixture.Connection, options => options.MaxBatchSize(200))
                .Options
        );
        var organization = await db
            .ClinicOrganizations.Where(x => x.ClinicId == fixture.ClinicId)
            .Select(x => x.OrganizationId)
            .SingleAsync();
        var clinics = new[] { fixture.ClinicId }
            .Concat(Enumerable.Range(1, Clinics - 1).Select(_ => Guid.NewGuid()))
            .ToArray();
        foreach (var clinic in clinics.Skip(1))
        {
            db.AddRange(
                new Clinic(clinic, $"Gabinete de teste {Array.IndexOf(clinics, clinic)}"),
                new ClinicOrganization(clinic, organization)
            );
        }

        await db.SaveChangesAsync();
        var hours = new AvailabilityDefinition(
            true,
            Enumerable.Range(1, 5).Select(x => new WeeklyWindow(x, 8 * 60, 20 * 60)).ToArray(),
            [],
            0
        );
        var resources = new List<Resource>();
        foreach (var clinic in clinics)
        {
            var regular = new Service(clinic, "Consulta", 30, 35);
            db.Add(regular);
            var machines = Enumerable
                .Range(1, 2)
                .Select(i =>
                {
                    var equipment = new Equipment(clinic, $"Laser de teste {i}", true, cleanupMinutes: 5);
                    var service = new Service(clinic, $"Laser {i}", 30, 45, equipmentId: equipment.Id);
                    db.AddRange(equipment, service);
                    return service;
                })
                .ToArray();
            for (var i = 0; i < Professionals; i++)
            {
                var (id, _, staffId) = await FixtureStaffProvisioning.PractitionerAccountAsync(
                    fixture,
                    $"Profissional {i + 1}",
                    clinic
                );
                var practitioner = await db
                    .Practitioners.AsNoTracking()
                    .SingleAsync(x => x.Id == id && x.ClinicId == clinic);
                db.PractitionerAvailability.Add(
                    new PractitionerAvailability(clinic, id, "Europe/Lisbon", hours)
                );
                resources.Add(
                    new Resource(
                        practitioner,
                        staffId,
                        regular,
                        machines[i / (Professionals / machines.Length)]
                    )
                );
            }
        }

        var settings = new OnlineBookingSettings(fixture.ClinicId, Slug);
        settings.Update(true, Slug, 0, 30, [resources[0].Machine.Id], null);
        db.OnlineBookingSettings.Add(settings);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        // All generated rows are new and fully built before tracking. Avoid rescanning each batch for every clinic lookup.
        db.ChangeTracker.AutoDetectChangesEnabled = false;

        string[] givenNames =
        [
            "Ana",
            "Inês",
            "João",
            "José",
            "Luís",
            "Maria",
            "Pedro",
            "Rita",
            "Rui",
            "Sofia",
        ];
        string[] surnames =
        [
            "Costa",
            "Ferreira",
            "Gomes",
            "Martins",
            "Oliveira",
            "Pereira",
            "Rodrigues",
            "Santos",
            "Silva",
            "Sousa",
        ];
        var random = new Random(7341);
        var patients = Enumerable
            .Range(0, Patients)
            .Select(i => new Patient(
                organization,
                $"{givenNames[random.Next(givenNames.Length)]} {surnames[random.Next(surnames.Length)]} {i:D5}",
                Day.AddYears(-2),
                birthDate: new DateOnly(1950, 1, 1).AddDays(random.Next(55 * 365))
            ))
            .ToArray();
        foreach (var batch in patients.Chunk(1000))
        {
            db.Patients.AddRange(batch);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
        }

        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Lisbon");
        var appointments = 0;
        var movements = 0;
        var messages = 0;
        for (var week = -HistoryWeeks; week < FutureWeeks; week++)
        {
            var mappings = await db.ClinicOrganizations.ToListAsync();
            for (var weekday = 0; weekday < 5; weekday++)
            {
                var localDay = Day.Date.AddDays(week * 7 + weekday);
                for (var slot = 0; slot < Slots; slot++)
                {
                    var localStart = localDay.AddHours(8).AddMinutes(slot * 35);
                    var start = new DateTimeOffset(
                        TimeZoneInfo.ConvertTimeToUtc(localStart, zone),
                        TimeSpan.Zero
                    );
                    for (var p = 0; p < resources.Count; p++)
                    {
                        var resource = resources[p];
                        var patient = patients[appointments * 137 % Patients];
                        var service =
                            slot % (Professionals / 2) == p % (Professionals / 2)
                                ? resource.Machine
                                : resource.Regular;
                        var appointment = Appointment.Schedule(
                            service.ClinicId,
                            patient,
                            service,
                            resource.Practitioner,
                            start,
                            null,
                            null,
                            null
                        );
                        appointment.AssignStaff(organization, resource.StaffId);
                        appointment.SetEquipmentCleanup(5);
                        if (appointment.EndsAt <= Now)
                        {
                            var status = random.Next(100) switch
                            {
                                < 8 => AppointmentStatus.Cancelled,
                                < 12 => AppointmentStatus.NoShow,
                                _ => AppointmentStatus.Completed,
                            };
                            appointment.Transition(status, appointment.EndsAt);
                            if (status == AppointmentStatus.Completed && appointments % 5 != 0)
                            {
                                db.CashMovements.Add(
                                    CashMovement.Create(
                                        service.ClinicId,
                                        CashMovementType.Income,
                                        (PaymentMethod)(1 + appointments % 3),
                                        service.Price,
                                        "Pagamento sintético",
                                        "benchmark",
                                        appointment.EndsAt,
                                        appointment.Id,
                                        patient.Id,
                                        cashDate: appointments % 11 == 0
                                            ? null
                                            : DateOnly.FromDateTime(localDay)
                                    )
                                );
                                movements++;
                            }

                            if (status == AppointmentStatus.Completed && week >= -12 && appointments % 2 == 0)
                            {
                                var message = Reminder(appointment, appointment.StartsAt.AddDays(-1));
                                message.MarkAccepted(null, message.NextAttemptAt);
                                message.MarkDelivered(null, message.NextAttemptAt.AddMinutes(1));
                                db.Add(message);
                                messages++;
                            }
                        }
                        else if (start > Now.AddMinutes(30) && appointments % 39 == 0)
                        {
                            appointment.MarkOnlineRequest(Now);
                        }

                        db.Appointments.Add(appointment);
                        appointments++;
                    }
                }
            }

            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            Assert.Equal(Clinics, mappings.Count);
        }

        var due = await db
            .Appointments.AsNoTracking()
            .Where(x => x.StartsAt >= Now.AddHours(12) && x.StartsAt < Now.AddHours(36) && !x.PendingApproval)
            .OrderBy(x => x.StartsAt)
            .ThenBy(x => x.PractitionerId)
            .Take(100)
            .ToListAsync();
        Assert.Equal(100, due.Count);
        db.AddRange(due.Select(x => Reminder(x, x.StartsAt.AddDays(-1))));
        db.AddRange(
            patients
                .Where(x => x.BirthDate!.Value.Month == Day.Month && x.BirthDate.Value.Day == Day.Day)
                .Select(patient =>
                    OutboxMessage.Create(
                        fixture.ClinicId,
                        organization,
                        "sms",
                        "synthetic-recipient",
                        null,
                        null,
                        "Mensagem sintética",
                        BirthdaySchedule.Key(organization, patient.Id, Day.Year),
                        BirthdaySchedule.MessageType,
                        notBefore: Now,
                        birthdayPatientId: patient.Id,
                        expiresAt: Day.AddDays(1),
                        createdAt: Now
                    )
                )
        );
        messages += db.ChangeTracker.Entries<OutboxMessage>().Count();
        await db.SaveChangesAsync();

        await db.Database.ExecuteSqlRawAsync("VACUUM (ANALYZE)");
        return (
            resources[0].Machine.Id,
            resources[0].Practitioner.Id,
            $"{Clinics} gabinetes, {resources.Count} profissionais, {Patients} pacientes, {appointments} marcações, {movements} movimentos, {messages} mensagens"
        );
    }

    private static OutboxMessage Reminder(Appointment appointment, DateTimeOffset due)
    {
        return OutboxMessage.Create(
            appointment.ClinicId,
            appointment.OrganizationId,
            "sms",
            "synthetic-recipient",
            null,
            null,
            "Lembrete sintético",
            $"benchmark:{appointment.Id}",
            AppointmentNotificationPlanner.Reminder,
            notBefore: due,
            appointmentId: appointment.Id,
            appointmentStartsAt: appointment.StartsAt,
            createdAt: due.AddDays(-2)
        );
    }
}
