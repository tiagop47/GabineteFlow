using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Repositories;
using GabineteFlow.Scheduling.Availability;
using GabineteFlow.Scheduling.Services;
using GabineteFlow.Scheduling.SmartScheduling;
using GabineteFlow.Scheduling.SmartScheduling.Matching;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Infrastructure.Integration.Tests;

// Two-connection PostgreSQL barrier regression tests for scheduling, online booking and catalogue races.
public sealed partial class SchedulingConcurrencyTests(PostgresFixture fixture)
    : IClassFixture<PostgresFixture>
{
    private sealed class PauseSave(int triggerOnCall = 1, Exception? throwInstead = null)
        : SaveChangesInterceptor
    {
        private int calls;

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
            if (Interlocked.Increment(ref calls) != triggerOnCall)
            {
                return result;
            }

            Reached.TrySetResult();
            if (throwInstead is not null)
            {
                throw throwInstead;
            }

            await Continue.Task.WaitAsync(ct);
            return result;
        }
    }

    private sealed class NoOpCommunicationPrivacy : ICommunicationPrivacyService
    {
        public Task ErasePatientMessagesAsync(Guid organizationId, Guid patientId, CancellationToken ct)
        {
            return Task.CompletedTask;
        }
    }

    private sealed class InlineCommunicationsDb(ApplicationDbContext db) : ICommunicationsDatabase
    {
        public DbContext Context => db;
    }

    private sealed class NoOpXd : IXdIntegrationService
    {
        public Guid ConnectionId { get; } = Guid.NewGuid();
        public XdCapabilities Capabilities => new(false, false, false);

        public Task<XdCustomer?> GetCustomerAsync(int id, CancellationToken ct)
        {
            return Task.FromResult<XdCustomer?>(null);
        }

        public Task<IReadOnlyList<XdCustomer>> SearchCustomersAsync(
            string query,
            int afterId,
            CancellationToken ct
        )
        {
            return Task.FromResult<IReadOnlyList<XdCustomer>>([]);
        }

        public Task<IReadOnlyList<XdCustomer>> GetAllCustomersAsync(CancellationToken ct)
        {
            return Task.FromResult<IReadOnlyList<XdCustomer>>([]);
        }

        public Task<IReadOnlyList<XdCustomerBirthday>> GetCustomerBirthdaysAsync(
            IReadOnlyCollection<string> customerKeys,
            CancellationToken ct
        )
        {
            return Task.FromResult<IReadOnlyList<XdCustomerBirthday>>([]);
        }

        public Task<XdContactWriteResult> WriteCustomerContactAsync(
            int customerId,
            string customerKey,
            XdContactField field,
            string? expected,
            string value,
            CancellationToken ct
        )
        {
            throw new NotSupportedException();
        }

        public Task<IReadOnlyList<XdMethodTotal>> GetDailyTotalsAsync(DateOnly date, CancellationToken ct)
        {
            return Task.FromResult<IReadOnlyList<XdMethodTotal>>([]);
        }

        public Task<IReadOnlyList<XdEmployee>> GetEmployeesAsync(CancellationToken ct)
        {
            return Task.FromResult<IReadOnlyList<XdEmployee>>([]);
        }

        public Task<IReadOnlyList<XdEmployeeDailyTotal>> GetDailyTotalsByEmployeeAsync(
            DateOnly date,
            CancellationToken ct
        )
        {
            return Task.FromResult<IReadOnlyList<XdEmployeeDailyTotal>>([]);
        }

        public Task<IReadOnlyList<XdBilledDay>> GetBilledDaysAsync(
            IReadOnlyCollection<string> customerKeys,
            DateOnly from,
            DateOnly to,
            CancellationToken ct
        )
        {
            return Task.FromResult<IReadOnlyList<XdBilledDay>>([]);
        }

        public Task<XdArticleCatalog> GetArticleCatalogAsync(CancellationToken ct)
        {
            return Task.FromResult(new XdArticleCatalog(ConnectionId, [], [], new HashSet<string>(), 0));
        }
    }

    private sealed class AssertOutsideTransactionModules(ApplicationDbContext db) : IOrganizationModules
    {
        public int Calls { get; private set; }

        public Task<bool> HasModuleAsync(Guid organizationId, string module, CancellationToken ct)
        {
            Assert.Null(db.Database.CurrentTransaction);
            Calls++;
            return Task.FromResult(true);
        }
    }

    private ApplicationDbContext Database(params IInterceptor[] interceptors)
    {
        return new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(fixture.Connection)
                .AddInterceptors(interceptors)
                .Options
        );
    }

    private async Task<Guid> OrganizationIdAsync()
    {
        await using var db = Database();
        return await db
            .ClinicOrganizations.Where(x => x.ClinicId == fixture.ClinicId)
            .Select(x => x.OrganizationId)
            .SingleAsync();
    }

    private async Task<(
        Guid OrganizationId,
        Guid ServiceId,
        Guid PractitionerId,
        Guid StaffId,
        DateTimeOffset Slot
    )> SeedBookableSetupAsync(string tag, Guid? equipmentId = null)
    {
        var orgId = await OrganizationIdAsync();
        var context = new ClinicContext(fixture.ClinicId, "concurrency-seed");
        var practitionerId = await FixtureStaffProvisioning.PractitionerAsync(fixture, $"Prof {tag}");
        var slot = new DateTimeOffset(2033, 4, 4, 10, 0, 0, TimeSpan.Zero); // Monday 10:00 UTC
        await using var db = Database();
        var clinic = new ClinicRepository(db, TimeProvider.System);
        var service = new Service(fixture.ClinicId, $"Serviço {tag}", 30, 30, equipmentId: equipmentId);
        await clinic.AddServiceAsync(service, context.ActorId, default);
        await new AvailabilityRepository(db, TimeProvider.System).UpdateAsync(
            context,
            practitionerId,
            new AvailabilityDefinition(true, [new WeeklyWindow((int)slot.DayOfWeek, 8 * 60, 18 * 60)], [], 0),
            default
        );
        var staffId = await db
            .PractitionerStaffLinks.Where(x =>
                x.ClinicId == fixture.ClinicId && x.PractitionerId == practitionerId
            )
            .Select(x => x.StaffMemberId)
            .SingleAsync();
        return (orgId, service.Id, practitionerId, staffId, slot);
    }

    [PostgresFact]
    public async Task Online_approval_with_existing_patient_rejects_concurrently_anonymized_patient()
    {
        var seed = await SeedBookableSetupAsync("f1-anon");
        var (appointmentId, unverifiedId) = await SeedPendingRequestAsync(
            seed.ServiceId,
            seed.PractitionerId,
            seed.Slot,
            "f1-anon"
        );
        Guid existingId;
        await using (var setup = Database())
        {
            var existing = new Patient(seed.OrganizationId, "Cliente Existente", DateTimeOffset.UtcNow);
            setup.Patients.Add(existing);
            await setup.SaveChangesAsync();
            existingId = existing.Id;
        }

        var pause = new PauseSave();
        await using var anonDb = Database(pause);
        await using var approveDb = Database();
        var context = new ClinicContext(fixture.ClinicId, "reception");

        var anonymize = Record.ExceptionAsync(() =>
            new PatientPrivacyRepository(
                anonDb,
                TimeProvider.System,
                new NoOpCommunicationPrivacy(),
                new PreferencesService(new InlineCommunicationsDb(anonDb), TimeProvider.System)
            ).AnonymizeAsync(context, seed.OrganizationId, existingId, 1, default)
        );
        await pause.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var approve = Record.ExceptionAsync(() =>
            new ClinicRepository(approveDb, TimeProvider.System).ApproveOnlineAppointmentAsync(
                context,
                appointmentId,
                1,
                existingId,
                default
            )
        );
        try
        {
            // Approval must wait on schedule-patient:existingId held by anonymization.
            await Task.Delay(200);
            Assert.False(approve.IsCompleted);
        }
        finally
        {
            pause.Continue.TrySetResult();
            await Task.WhenAll(anonymize, approve).WaitAsync(TimeSpan.FromSeconds(10));
        }

        Assert.Null(await anonymize);
        Assert.IsType<ConflictException>(await approve);

        await using var check = Database();
        var row = await check.Appointments.AsNoTracking().SingleAsync(x => x.Id == appointmentId);
        Assert.True(row.PendingApproval);
        Assert.Equal(unverifiedId, row.PatientId);
        Assert.True((await check.Patients.AsNoTracking().SingleAsync(x => x.Id == unverifiedId)).Active);
    }

    [PostgresFact]
    public async Task Online_approval_keeps_unverified_patient_active_when_concurrent_booking_uses_it()
    {
        var seed = await SeedBookableSetupAsync("f1-retire");
        var (appointmentId, unverifiedId) = await SeedPendingRequestAsync(
            seed.ServiceId,
            seed.PractitionerId,
            seed.Slot,
            "f1-retire"
        );
        Guid existingId;
        await using (var setup = Database())
        {
            var existing = new Patient(seed.OrganizationId, "Cliente Habitual", DateTimeOffset.UtcNow);
            setup.Patients.Add(existing);
            await setup.SaveChangesAsync();
            existingId = existing.Id;
        }

        // Conn B starts booking another appointment for unverifiedId and pauses before commit.
        var pause = new PauseSave();
        await using var bookDb = Database(pause);
        await using var approveDb = Database();
        var context = new ClinicContext(fixture.ClinicId, "reception");

        var bookOther = Record.ExceptionAsync(() =>
            new AppointmentApplication(
                new ClinicRepository(bookDb, TimeProvider.System),
                TimeProvider.System
            ).ScheduleAsync(
                context,
                new ScheduleAppointment(
                    unverifiedId,
                    seed.ServiceId,
                    seed.PractitionerId,
                    seed.Slot.AddHours(2).ToString("O")
                ),
                $"other-{Guid.NewGuid():N}",
                default
            )
        );
        await pause.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var approve = Record.ExceptionAsync(() =>
            new ClinicRepository(approveDb, TimeProvider.System).ApproveOnlineAppointmentAsync(
                context,
                appointmentId,
                1,
                existingId,
                default
            )
        );
        try
        {
            // Approval waits on schedule-patient:unverifiedId while the competing booking holds it.
            await Task.Delay(200);
            Assert.False(approve.IsCompleted);
        }
        finally
        {
            pause.Continue.TrySetResult();
            await Task.WhenAll(bookOther, approve).WaitAsync(TimeSpan.FromSeconds(10));
        }

        Assert.Null(await bookOther);
        Assert.Null(await approve);

        await using var check = Database();
        var duplicate = await check.Patients.AsNoTracking().SingleAsync(x => x.Id == unverifiedId);
        Assert.True(duplicate.Active);
    }

    [PostgresFact]
    public async Task Failure_during_duplicate_retirement_rolls_back_the_online_approval()
    {
        var seed = await SeedBookableSetupAsync("f1-rollback");
        var (appointmentId, unverifiedId) = await SeedPendingRequestAsync(
            seed.ServiceId,
            seed.PractitionerId,
            seed.Slot,
            "f1-rollback"
        );
        Guid existingId;
        await using (var setup = Database())
        {
            var existing = new Patient(seed.OrganizationId, "Cliente Rollback", DateTimeOffset.UtcNow);
            setup.Patients.Add(existing);
            await setup.SaveChangesAsync();
            existingId = existing.Id;
        }

        // Fail on the 2nd SaveChanges (retiring the unverified patient inside the same transaction).
        var failSecondSave = new PauseSave(2, new InvalidOperationException("Simulated retirement failure."));
        await using var approveDb = Database(failSecondSave);
        var context = new ClinicContext(fixture.ClinicId, "reception");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new ClinicRepository(approveDb, TimeProvider.System).ApproveOnlineAppointmentAsync(
                context,
                appointmentId,
                1,
                existingId,
                default
            )
        );

        await using var check = Database();
        var row = await check.Appointments.AsNoTracking().SingleAsync(x => x.Id == appointmentId);
        Assert.True(row.PendingApproval);
        Assert.Equal(unverifiedId, row.PatientId);
        Assert.Equal(1, row.Version);
        Assert.True((await check.Patients.AsNoTracking().SingleAsync(x => x.Id == unverifiedId)).Active);
    }

    [PostgresFact]
    public async Task Approval_with_existing_patient_returns_412_when_already_approved_and_409_when_expired()
    {
        var seed = await SeedBookableSetupAsync("f1-status");
        var (approvedId, _) = await SeedPendingRequestAsync(
            seed.ServiceId,
            seed.PractitionerId,
            seed.Slot,
            "f1-approved"
        );
        var (expiredId, _) = await SeedPendingRequestAsync(
            seed.ServiceId,
            seed.PractitionerId,
            seed.Slot.AddHours(1),
            "f1-expired"
        );
        Guid existingId;
        await using (var setup = Database())
        {
            var existing = new Patient(seed.OrganizationId, "Cliente Estado", DateTimeOffset.UtcNow);
            setup.Patients.Add(existing);
            await setup.SaveChangesAsync();
            existingId = existing.Id;
            await setup.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE \"Appointments\" SET \"OnlineRequestExpiresAt\" = CURRENT_TIMESTAMP - interval '1 minute' WHERE \"Id\" = {expiredId}"
            );
        }

        var context = new ClinicContext(fixture.ClinicId, "reception");
        await using var db = Database();
        var repo = new ClinicRepository(db, TimeProvider.System);
        await repo.ApproveOnlineAppointmentAsync(context, approvedId, 1, null, default);

        await Assert.ThrowsAsync<StaleVersionException>(() =>
            repo.ApproveOnlineAppointmentAsync(context, approvedId, 1, existingId, default)
        );
        await Assert.ThrowsAsync<ConflictException>(() =>
            repo.ApproveOnlineAppointmentAsync(context, expiredId, 1, existingId, default)
        );
    }

    [PostgresFact]
    public async Task Schedule_waits_for_concurrent_service_equipment_link_and_enforces_machine_conflict()
    {
        var context = new ClinicContext(fixture.ClinicId, "reception");
        Guid machineId;
        await using (var eqDb = Database())
        {
            var created = await new EquipmentRepository(eqDb, TimeProvider.System).CreateAsync(
                context,
                new CreateEquipment($"Laser {Guid.NewGuid():N}"[..20]),
                default
            );
            machineId = created.Id;
        }

        var seed = await SeedBookableSetupAsync("f2-svc-eq");
        var secondPractitioner = await FixtureStaffProvisioning.PractitionerAsync(fixture, "Prof f2-svc-2");
        Guid occupyingServiceId;
        Guid patient1;
        Guid patient2;
        await using (var setup = Database())
        {
            var clinic = new ClinicRepository(setup, TimeProvider.System);
            var eqService = new Service(
                fixture.ClinicId,
                "Serviço com Máquina",
                30,
                40,
                equipmentId: machineId
            );
            await clinic.AddServiceAsync(eqService, context.ActorId, default);
            occupyingServiceId = eqService.Id;
            var p1 = new Patient(seed.OrganizationId, "Paciente 1", DateTimeOffset.UtcNow);
            var p2 = new Patient(seed.OrganizationId, "Paciente 2", DateTimeOffset.UtcNow);
            setup.Patients.AddRange(p1, p2);
            await setup.SaveChangesAsync();
            patient1 = p1.Id;
            patient2 = p2.Id;

            // Occupy machineId at seed.Slot with secondPractitioner.
            await new AppointmentApplication(clinic, TimeProvider.System).ScheduleAsync(
                context,
                new ScheduleAppointment(
                    patient1,
                    occupyingServiceId,
                    secondPractitioner,
                    seed.Slot.ToString("O")
                ),
                $"hold-{Guid.NewGuid():N}",
                default
            );
        }

        // Conn B links the occupied machineId to seed.ServiceId (which had EquipmentId = null) and pauses before commit.
        var pause = new PauseSave();
        await using var updateDb = Database(pause);
        await using var bookDb = Database();

        var linkMachine = Record.ExceptionAsync(() =>
            new ClinicRepository(updateDb, TimeProvider.System).UpdateServiceAsync(
                context,
                seed.ServiceId,
                new UpdateService("Serviço atualizado", 30, 30, null, 1) { EquipmentId = machineId },
                default
            )
        );
        await pause.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var book = Record.ExceptionAsync(() =>
            new AppointmentApplication(
                new ClinicRepository(bookDb, TimeProvider.System),
                TimeProvider.System
            ).ScheduleAsync(
                context,
                new ScheduleAppointment(
                    patient2,
                    seed.ServiceId,
                    seed.PractitionerId,
                    seed.Slot.ToString("O")
                ),
                $"book-{Guid.NewGuid():N}",
                default
            )
        );
        try
        {
            await Task.Delay(200);
            Assert.False(book.IsCompleted);
        }
        finally
        {
            pause.Continue.TrySetResult();
            await Task.WhenAll(linkMachine, book).WaitAsync(TimeSpan.FromSeconds(10));
        }

        Assert.Null(await linkMachine);
        Assert.IsType<ConflictException>(await book);

        await using var check = Database();
        Assert.False(
            await check.Appointments.AnyAsync(x =>
                x.ClinicId == fixture.ClinicId && x.PatientId == patient2 && x.StartsAt == seed.Slot
            )
        );
    }

    [PostgresFact]
    public async Task Schedule_waits_for_concurrent_anonymization_and_never_books_for_anonymized_patient()
    {
        var seed = await SeedBookableSetupAsync("f2-anon");
        Guid patientId;
        await using (var setup = Database())
        {
            var patient = new Patient(seed.OrganizationId, "Paciente Anon", DateTimeOffset.UtcNow);
            setup.Patients.Add(patient);
            await setup.SaveChangesAsync();
            patientId = patient.Id;
        }

        var pause = new PauseSave();
        await using var anonDb = Database(pause);
        await using var bookDb = Database();
        var context = new ClinicContext(fixture.ClinicId, "reception");

        var anonymize = Record.ExceptionAsync(() =>
            new PatientPrivacyRepository(
                anonDb,
                TimeProvider.System,
                new NoOpCommunicationPrivacy(),
                new PreferencesService(new InlineCommunicationsDb(anonDb), TimeProvider.System)
            ).AnonymizeAsync(context, seed.OrganizationId, patientId, 1, default)
        );
        await pause.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var book = Record.ExceptionAsync(() =>
            new AppointmentApplication(
                new ClinicRepository(bookDb, TimeProvider.System),
                TimeProvider.System
            ).ScheduleAsync(
                context,
                new ScheduleAppointment(
                    patientId,
                    seed.ServiceId,
                    seed.PractitionerId,
                    seed.Slot.ToString("O")
                ),
                $"anon-book-{Guid.NewGuid():N}",
                default
            )
        );
        try
        {
            await Task.Delay(200);
            Assert.False(book.IsCompleted);
        }
        finally
        {
            pause.Continue.TrySetResult();
            await Task.WhenAll(anonymize, book).WaitAsync(TimeSpan.FromSeconds(10));
        }

        Assert.Null(await anonymize);
        Assert.IsType<DomainException>(await book);

        await using var check = Database();
        Assert.False(await check.Appointments.AnyAsync(x => x.PatientId == patientId));
    }

    [PostgresFact]
    public async Task Public_booking_rejects_practitioner_whose_staff_was_deactivated_concurrently()
    {
        var seed = await SeedBookableSetupAsync("f2-pub-staff");
        Guid patientId;
        await using (var setup = Database())
        {
            var patient = new Patient(seed.OrganizationId, "Paciente Público", DateTimeOffset.UtcNow);
            setup.Patients.Add(patient);
            await setup.SaveChangesAsync();
            patientId = patient.Id;
        }

        // Deactivate the linked StaffMember while Practitioner.Active remains true.
        await using (var deactivate = Database())
        {
            var staff = await deactivate.StaffMembers.SingleAsync(x =>
                x.OrganizationId == seed.OrganizationId && x.Id == seed.StaffId
            );
            staff.Change(staff.Name, false, staff.TransferBufferMinutes);
            await deactivate.SaveChangesAsync();
        }

        await using var db = Database();
        var app = new AppointmentApplication(
            new ClinicRepository(db, TimeProvider.System),
            TimeProvider.System
        );
        await Assert.ThrowsAsync<ConflictException>(() =>
            app.ScheduleAsync(
                new ClinicContext(fixture.ClinicId, OnlineBookingService.Actor),
                new ScheduleAppointment(
                    patientId,
                    seed.ServiceId,
                    seed.PractitionerId,
                    seed.Slot.ToString("O")
                ),
                $"pub-{Guid.NewGuid():N}",
                default,
                true
            )
        );
    }

    [PostgresFact]
    public async Task Smart_scheduling_approve_checks_license_only_outside_the_advisory_lock_transaction()
    {
        var seed = await SeedBookableSetupAsync("f4-smart");
        var context = new ClinicContext(fixture.ClinicId, "reception");
        Guid vacancyId;
        Guid entryId;
        WaitlistSuggestion suggestion;
        await using (var setup = Database())
        {
            var p1 = new Patient(seed.OrganizationId, "Paciente Cancelado", DateTimeOffset.UtcNow);
            var p2 = new Patient(seed.OrganizationId, "Paciente Espera", DateTimeOffset.UtcNow);
            setup.Patients.AddRange(p1, p2);
            await setup.SaveChangesAsync();

            var repo = new ClinicRepository(setup, TimeProvider.System);
            var app = new AppointmentApplication(repo, TimeProvider.System);
            var created = await app.ScheduleAsync(
                context,
                new ScheduleAppointment(p1.Id, seed.ServiceId, seed.PractitionerId, seed.Slot.ToString("O")),
                $"vac-{Guid.NewGuid():N}",
                default
            );
            vacancyId = created.Appointment.Id;
            await app.TransitionAsync(
                context,
                vacancyId,
                created.Appointment.Version,
                AppointmentStatus.Cancelled,
                default
            );

            var xdLinks = new XdCustomerLinkRepository(setup, TimeProvider.System);
            var xd = new NoOpXd();
            var clinicApp = new ClinicApplication(
                repo,
                repo,
                repo,
                repo,
                xdLinks,
                xd,
                TimeProvider.System,
                modules: null,
                new AppointmentApplication(repo, TimeProvider.System),
                new CashRegisterApplicationService(repo, repo, repo, xd, TimeProvider.System),
                new ClinicalRecordsApplicationService(repo, repo, repo, TimeProvider.System),
                new XdCustomerSyncApplicationService(repo, xdLinks, xd, TimeProvider.System),
                new ClinicCatalogApplicationService(repo)
            );
            var modules = new AssertOutsideTransactionModules(setup);
            var smart = new SmartSchedulingService(
                setup,
                clinicApp,
                repo,
                new WaitlistMatcher(),
                TimeProvider.System,
                modules
            );
            var added = await smart.AddAsync(
                context,
                new AddWaitlistEntry(
                    p2.Id,
                    seed.ServiceId,
                    seed.PractitionerId,
                    seed.Slot.AddHours(-1).ToString("O"),
                    seed.Slot.AddHours(2).ToString("O")
                ),
                default
            );
            entryId = added.Id;
            suggestion = Assert.Single(await smart.SuggestionsAsync(fixture.ClinicId, vacancyId, default));
        }

        await using var approveDb = Database();
        var approveRepo = new ClinicRepository(approveDb, TimeProvider.System);
        var approveXdLinks = new XdCustomerLinkRepository(approveDb, TimeProvider.System);
        var approveXd = new NoOpXd();
        var approveClinic = new ClinicApplication(
            approveRepo,
            approveRepo,
            approveRepo,
            approveRepo,
            approveXdLinks,
            approveXd,
            TimeProvider.System,
            modules: null,
            new AppointmentApplication(approveRepo, TimeProvider.System),
            new CashRegisterApplicationService(
                approveRepo,
                approveRepo,
                approveRepo,
                approveXd,
                TimeProvider.System
            ),
            new ClinicalRecordsApplicationService(approveRepo, approveRepo, approveRepo, TimeProvider.System),
            new XdCustomerSyncApplicationService(approveRepo, approveXdLinks, approveXd, TimeProvider.System),
            new ClinicCatalogApplicationService(approveRepo)
        );
        var guardModules = new AssertOutsideTransactionModules(approveDb);
        var approveSmart = new SmartSchedulingService(
            approveDb,
            approveClinic,
            approveRepo,
            new WaitlistMatcher(),
            TimeProvider.System,
            guardModules
        );

        var booked = await approveSmart.ApproveAsync(
            context,
            entryId,
            new ApproveWaitlistSuggestion(
                vacancyId,
                suggestion.Version,
                suggestion.StartsAt,
                suggestion.EndsAt,
                suggestion.ServiceId,
                suggestion.PractitionerId,
                suggestion.EquipmentId
            ),
            default
        );

        Assert.NotNull(booked);
        Assert.Equal(1, guardModules.Calls);
    }

    [PostgresFact]
    public async Task Add_and_update_service_serialize_against_concurrent_equipment_deactivation()
    {
        var context = new ClinicContext(fixture.ClinicId, "admin");
        EquipmentView machine;
        await using (var setup = Database())
        {
            machine = await new EquipmentRepository(setup, TimeProvider.System).CreateAsync(
                context,
                new CreateEquipment($"Máquina {Guid.NewGuid():N}"[..20]),
                default
            );
        }

        var pause = new PauseSave();
        await using var deactivateDb = Database(pause);
        await using var addServiceDb = Database();

        var deactivate = Record.ExceptionAsync(() =>
            new EquipmentRepository(deactivateDb, TimeProvider.System).UpdateAsync(
                context,
                machine.Id,
                new UpdateEquipment(machine.Name, false, machine.Version),
                default
            )
        );
        await pause.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var addService = Record.ExceptionAsync(() =>
            new ClinicRepository(addServiceDb, TimeProvider.System).AddServiceAsync(
                new Service(fixture.ClinicId, "Serviço Corrida", 30, 20, equipmentId: machine.Id),
                context.ActorId,
                default
            )
        );
        try
        {
            await Task.Delay(200);
            Assert.False(addService.IsCompleted);
        }
        finally
        {
            pause.Continue.TrySetResult();
            await Task.WhenAll(deactivate, addService).WaitAsync(TimeSpan.FromSeconds(10));
        }

        Assert.Null(await deactivate);
        Assert.IsType<DomainException>(await addService);
    }

    [PostgresFact]
    public async Task Concurrent_initial_online_booking_settings_creation_returns_412_not_slug_conflict()
    {
        var clinicId = Guid.NewGuid();
        var context = new ClinicContext(clinicId, "admin");
        await using (var setup = Database())
        {
            var clinic = new Clinic(clinicId, $"Gabinete {Guid.NewGuid():N}"[..20]);
            setup.Clinics.Add(clinic);
            await setup.SaveChangesAsync();
        }

        var pause = new PauseSave();
        await using var firstDb = Database(pause);
        await using var secondDb = Database();

        var firstSettings = new OnlineBookingSettings(clinicId, $"slug-a-{Guid.NewGuid():N}"[..24]);
        firstSettings.Update(false, firstSettings.Slug, 12, 30, [], null);
        var secondSettings = new OnlineBookingSettings(clinicId, $"slug-b-{Guid.NewGuid():N}"[..24]);
        secondSettings.Update(false, secondSettings.Slug, 12, 30, [], null);

        var first = Record.ExceptionAsync(() =>
            new OnlineBookingRepository(firstDb).SaveSettingsAsync(firstSettings, true, context, default)
        );
        await pause.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var second = Record.ExceptionAsync(() =>
            new OnlineBookingRepository(secondDb).SaveSettingsAsync(secondSettings, true, context, default)
        );
        try
        {
            await Task.Delay(200);
            Assert.False(second.IsCompleted);
        }
        finally
        {
            pause.Continue.TrySetResult();
            await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10));
        }

        Assert.Null(await first);
        Assert.IsType<StaleVersionException>(await second);
    }

    [PostgresFact]
    public async Task Public_booking_prepare_phase_runs_concurrently_outside_clinic_lock()
    {
        await using var firstDb = Database();
        await using var secondDb = Database();
        var arrived = 0;
        var bothPrepared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var now = DateTimeOffset.UtcNow;

        Task<OnlineBookingReceipt> RunAsync(ApplicationDbContext db, string key)
        {
            return new OnlineBookingRepository(db).ExecuteRequestAsync(
                fixture.ClinicId,
                key,
                $"hash-{key}",
                now,
                async () =>
                {
                    // Both requests must meet inside prepare() simultaneously; holding the clinic lock here would deadlock.
                    // Use an async rendezvous instead of blocking a ThreadPool thread with Barrier.SignalAndWait.
                    if (Interlocked.Increment(ref arrived) == 2)
                    {
                        bothPrepared.TrySetResult();
                    }

                    await bothPrepared.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    return key;
                },
                prepared =>
                    Task.FromResult(
                        new OnlineBookingReceipt(
                            prepared[..8].ToUpperInvariant(),
                            now.AddDays(1),
                            now.AddDays(1).AddMinutes(30),
                            "Consulta",
                            "Ana"
                        )
                    ),
                default
            );
        }

        var results = await Task.WhenAll(
            RunAsync(firstDb, $"prep1-{Guid.NewGuid():N}"),
            RunAsync(secondDb, $"prep2-{Guid.NewGuid():N}")
        );

        Assert.Equal(2, results.Length);
    }
}
