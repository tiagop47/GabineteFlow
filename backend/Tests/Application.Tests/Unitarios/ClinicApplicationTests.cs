using System.Security.Claims;
using GabineteFlow.Api.Controllers;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Mappers;
using GabineteFlow.Application.Services;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Abstractions;
using GabineteFlow.Scheduling.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Primitives;
using Moq;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class ClinicApplicationTests
{
    private readonly Mock<IClinicRepository> repository = new();
    private readonly Mock<IXdCustomerLinkRepository> xdLinks = new();
    private readonly Mock<IXdIntegrationService> xd = new();
    private readonly ClinicContext context = new(Guid.NewGuid(), "actor");
    private static readonly DateTimeOffset Now = new(2026, 10, 4, 12, 0, 0, TimeSpan.Zero);
    private readonly ClinicApplication service;
    private readonly Dictionary<Guid, Patient> patients = [];
    private readonly Dictionary<Guid, Service> services = [];
    private readonly Dictionary<Guid, Practitioner> practitioners = [];
    private readonly Dictionary<Guid, ExternalCustomerReference> references = [];
    private readonly Dictionary<Guid, ClinicalRecord> records = [];

    public ClinicApplicationTests()
    {
        repository
            .Setup(x =>
                x.HasXdReferenceAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(false);
        xd.SetupGet(x => x.Capabilities).Returns(new XdCapabilities(false, false));
        repository
            .Setup(r => r.GetOrganizationIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(context.ClinicId);
        var clock = new FixedClock();
        service = new ClinicApplication(
            repository.Object,
            repository.Object,
            repository.Object,
            repository.Object,
            xdLinks.Object,
            xd.Object,
            clock,
            modules: null,
            new AppointmentApplication(repository.Object, clock),
            new CashRegisterApplicationService(
                repository.Object,
                repository.Object,
                repository.Object,
                xd.Object,
                clock
            ),
            new ClinicalRecordsApplicationService(
                repository.Object,
                repository.Object,
                repository.Object,
                clock
            ),
            new XdCustomerSyncApplicationService(repository.Object, xdLinks.Object, xd.Object, clock),
            new ClinicCatalogApplicationService(repository.Object)
        );
    }

    private void NoXdWrites()
    {
        xd.Verify(
            x =>
                x.WriteCustomerContactAsync(
                    It.IsAny<int>(),
                    It.IsAny<string>(),
                    It.IsAny<XdContactField>(),
                    It.IsAny<string?>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()
        {
            return Now;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Creating_a_patient_stores_normalized_contacts_without_writing_to_xd(bool customerWrite)
    {
        // Arrange
        xd.SetupGet(x => x.Capabilities).Returns(new XdCapabilities(true, true, customerWrite));
        repository
            .Setup(r => r.AddPatientAsync(It.IsAny<Patient>(), null, context, default))
            .Callback<Patient, ExternalCustomerReference?, ClinicContext, CancellationToken>(
                (patient, _, _, _) => patients[patient.Id] = patient
            )
            .Returns(Task.CompletedTask);

        // Act
        var result = await service.CreatePatientAsync(
            context,
            new CreatePatient(" Ana ", " ana@example.com "),
            default
        );

        // Assert
        Assert.Equal("Ana", result.Name);
        var saved = patients[result.Id];
        Assert.Equal(result.Id, saved.Id);
        Assert.Equal(context.ClinicId, saved.OrganizationId);
        Assert.Equal("Ana", saved.Name);
        Assert.Equal("ana@example.com", saved.Email);
        Assert.Equal(Now, saved.CreatedAt);
        NoXdWrites();
    }

    [Theory]
    [InlineData("", null)]
    [InlineData("Ana", "invalid")]
    public async Task Invalid_patient_never_reaches_persistence(string name, string? email)
    {
        // Arrange
        var request = new CreatePatient(name, email);

        // Act
        await Assert.ThrowsAsync<DomainException>(() =>
            service.CreatePatientAsync(context, request, default)
        );

        // Assert
        repository.Verify(
            r =>
                r.AddPatientAsync(
                    It.IsAny<Patient>(),
                    It.IsAny<ExternalCustomerReference?>(),
                    It.IsAny<ClinicContext>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task Creating_a_service_stores_its_price_duration_and_clinic()
    {
        // Arrange
        repository
            .Setup(r => r.AddServiceAsync(It.IsAny<Service>(), context.ActorId, default))
            .Callback<Service, string, CancellationToken>((item, _, _) => services[item.Id] = item)
            .Returns(Task.CompletedTask);

        // Act
        var result = await service.CreateServiceAsync(
            context,
            new CreateService(" Consulta ", 45, 35),
            default
        );

        // Assert
        var saved = services[result.Id];
        Assert.Equal("Consulta", saved.Name);
        Assert.Equal(45, saved.DurationMinutes);
        Assert.Equal(35, saved.Price);
        Assert.Equal(context.ClinicId, saved.ClinicId);
    }

    [Theory]
    [InlineData("", 30, 10)]
    [InlineData("Consulta", 0, 10)]
    [InlineData("Consulta", 30, -1)]
    public async Task Invalid_service_never_reaches_persistence(string name, int minutes, int price)
    {
        // Arrange
        var request = new CreateService(name, minutes, price);

        // Act
        await Assert.ThrowsAsync<DomainException>(() =>
            service.CreateServiceAsync(context, request, default)
        );

        // Assert
        repository.Verify(
            r => r.AddServiceAsync(It.IsAny<Service>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never
        );
    }

    [Fact]
    public async Task Creating_a_practitioner_stores_the_normalized_name_in_the_clinic()
    {
        // Arrange
        repository
            .Setup(r => r.AddPractitionerAsync(It.IsAny<Practitioner>(), context.ActorId, default))
            .Callback<Practitioner, string, CancellationToken>((item, _, _) => practitioners[item.Id] = item)
            .Returns(Task.CompletedTask);

        // Act
        var result = await service.CreatePractitionerAsync(
            context,
            new CreatePractitioner(" Maria "),
            default
        );

        // Assert
        var saved = practitioners[result.Id];
        Assert.Equal("Maria", saved.Name);
        Assert.Equal(context.ClinicId, saved.ClinicId);
    }

    [Fact]
    public async Task Invalid_practitioner_never_reaches_persistence()
    {
        // Arrange
        var request = new CreatePractitioner(" ");

        // Act
        await Assert.ThrowsAsync<DomainException>(() =>
            service.CreatePractitionerAsync(context, request, default)
        );

        // Assert
        repository.Verify(
            r =>
                r.AddPractitionerAsync(
                    It.IsAny<Practitioner>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task Missing_patient_reports_not_found()
    {
        // Arrange
        var id = Guid.NewGuid();
        repository.Setup(r => r.GetPatientAsync(context.ClinicId, id, default)).ReturnsAsync((Patient?)null);

        // Act
        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.GetPatientAsync(context.ClinicId, id, default)
        );

        // Assert
    }

    [Fact]
    public async Task Workspace_update_normalizes_values_and_preserves_concurrency_fields()
    {
        // Arrange
        UpdateWorkspace? savedWorkspace = null;
        var request = new UpdateWorkspace(" Novo ", "UTC", "Anterior", "Europe/Lisbon");
        repository
            .Setup(r => r.UpdateWorkspaceAsync(context, It.IsAny<UpdateWorkspace>(), default))
            .Callback<ClinicContext, UpdateWorkspace, CancellationToken>(
                (_, update, _) => savedWorkspace = update
            )
            .ReturnsAsync(new WorkspaceView(context.ClinicId, "Novo", "UTC"));

        // Act
        var result = await service.UpdateWorkspaceAsync(context, request, default);

        // Assert
        Assert.Equal("Novo", result.Name);
        Assert.NotNull(savedWorkspace);
        Assert.Equal("Novo", savedWorkspace.Name);
        Assert.Equal("UTC", savedWorkspace.TimeZone);
        Assert.Equal("Anterior", savedWorkspace.OriginalName);
        Assert.Equal("Europe/Lisbon", savedWorkspace.OriginalTimeZone);
    }

    [Fact]
    public async Task Invalid_workspace_never_reaches_persistence()
    {
        // Arrange
        var request = new UpdateWorkspace("Novo", "Invalid", "Anterior", "UTC");

        // Act
        await Assert.ThrowsAsync<DomainException>(() =>
            service.UpdateWorkspaceAsync(context, request, default)
        );

        // Assert
        repository.Verify(
            r =>
                r.UpdateWorkspaceAsync(
                    It.IsAny<ClinicContext>(),
                    It.IsAny<UpdateWorkspace>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    private (
        Patient Patient,
        Service Service,
        Practitioner Practitioner,
        ScheduleAppointment Request,
        Appointment Appointment
    ) Booking()
    {
        var patient = new Patient(context.ClinicId, "Ana", Now);
        var item = new Service(context.ClinicId, "Consulta", 30, 20);
        var practitioner = new Practitioner(context.ClinicId, "Maria");
        var request = new ScheduleAppointment(patient.Id, item.Id, practitioner.Id, Now.ToString("O"));
        return (
            patient,
            item,
            practitioner,
            request,
            Appointment.Schedule(context.ClinicId, patient, item, practitioner, Now, null, null, null)
        );
    }

    [Fact]
    public async Task Scheduling_stores_the_participants_price_and_duration()
    {
        // Arrange
        var b = Booking();
        Appointment? built = null;
        repository
            .Setup(r => r.ReplayAsync(context, "key", It.IsAny<string>(), default))
            .ReturnsAsync((CreatedAppointment?)null);
        repository
            .Setup(r =>
                r.AddAppointmentAsync(
                    context,
                    b.Patient.Id,
                    b.Service.Id,
                    b.Practitioner.Id,
                    "key",
                    It.IsAny<string>(),
                    It.IsAny<Func<Patient, Service, Practitioner, Appointment>>(),
                    default
                )
            )
            .ReturnsAsync(
                (
                    ClinicContext _,
                    Guid _,
                    Guid _,
                    Guid _,
                    string _,
                    string _,
                    Func<Patient, Service, Practitioner, Appointment> build,
                    CancellationToken _
                ) =>
                {
                    built = build(b.Patient, b.Service, b.Practitioner);
                    return new CreatedAppointment(built.ToDto("Ana", "Maria"), false);
                }
            );

        // Act
        var result = await service.ScheduleAsync(context, b.Request, "key", default);

        // Assert
        Assert.False(result.Replayed);
        Assert.NotNull(built);
        Assert.Equal(b.Patient.Id, built!.PatientId);
        Assert.Equal(b.Service.Id, built.ServiceId);
        Assert.Equal(b.Practitioner.Id, built.PractitionerId);
        Assert.Equal(20, built.ExpectedPrice);
        Assert.Equal(Now, built.StartsAt);
        Assert.Equal(Now.AddMinutes(30), built.EndsAt);
    }

    [Fact]
    public async Task Repeating_a_booking_returns_the_existing_appointment_without_adding_another()
    {
        // Arrange
        var b = Booking();
        var replay = new CreatedAppointment(b.Appointment.ToDto("Ana", "Maria"), true);
        repository
            .Setup(r => r.ReplayAsync(context, "key", It.IsAny<string>(), default))
            .ReturnsAsync(replay);

        // Act
        var result = await service.ScheduleAsync(context, b.Request, "key", default);

        // Assert
        Assert.Same(replay, result);

        repository.Verify(
            r =>
                r.AddAppointmentAsync(
                    It.IsAny<ClinicContext>(),
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<Func<Patient, Service, Practitioner, Appointment>>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task Missing_participant_in_repository_propagates_not_found()
    {
        // Arrange
        var b = Booking();
        repository
            .Setup(r => r.ReplayAsync(context, "key", It.IsAny<string>(), default))
            .ReturnsAsync((CreatedAppointment?)null);
        repository
            .Setup(r =>
                r.AddAppointmentAsync(
                    context,
                    b.Patient.Id,
                    b.Service.Id,
                    b.Practitioner.Id,
                    "key",
                    It.IsAny<string>(),
                    It.IsAny<Func<Patient, Service, Practitioner, Appointment>>(),
                    default
                )
            )
            .ThrowsAsync(new NotFoundException());

        // Act & Assert
        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.ScheduleAsync(context, b.Request, "key", default)
        );
    }

    [Theory]
    [InlineData("duration")]
    [InlineData("price")]
    [InlineData("date")]
    [InlineData("patient")]
    [InlineData("notes")]
    public async Task Invalid_booking_is_rejected_without_persisting(string invalid)
    {
        // Arrange
        var request = Booking().Request;
        request = invalid switch
        {
            "duration" => request with { DurationMinutes = 0 },
            "price" => request with { ExpectedPrice = -1 },
            "date" => request with { StartsAt = "invalid" },
            "patient" => request with { PatientId = Guid.Empty },
            _ => request with { AdministrativeNotes = new string('x', 1001) },
        };

        // Act
        await Assert.ThrowsAsync<DomainException>(() =>
            service.ScheduleAsync(context, request, "key", default)
        );

        // Assert
        repository.Verify(
            r =>
                r.AddAppointmentAsync(
                    It.IsAny<ClinicContext>(),
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<Func<Patient, Service, Practitioner, Appointment>>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Theory]
    [InlineData("invalid", 30)]
    [InlineData("2026-10-04T12:00:00Z", 0)]
    public async Task Invalid_reschedule_is_rejected_before_reading_appointment(string start, int duration)
    {
        // Arrange
        var request = new RescheduleAppointment(start, duration);

        // Act
        await Assert.ThrowsAsync<DomainException>(() =>
            service.RescheduleAsync(context, Guid.NewGuid(), 1, request, default)
        );

        // Assert
        repository.Verify(
            r =>
                r.UpdateAppointmentAsync(
                    It.IsAny<ClinicContext>(),
                    It.IsAny<Guid>(),
                    It.IsAny<int>(),
                    It.IsAny<Action<Appointment>>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task Confirming_an_appointment_returns_the_confirmed_state_and_new_version()
    {
        // Arrange
        var b = Booking();
        repository
            .Setup(r =>
                r.UpdateAppointmentAsync(
                    context,
                    b.Appointment.Id,
                    1,
                    It.IsAny<Action<Appointment>>(),
                    "Appointment.Confirmed",
                    default
                )
            )
            .ReturnsAsync(
                (ClinicContext _, Guid _, int _, Action<Appointment> change, string _, CancellationToken _) =>
                {
                    change(b.Appointment);
                    return b.Appointment.ToDto("Ana", "Maria");
                }
            );

        // Act
        var result = await service.TransitionAsync(
            context,
            b.Appointment.Id,
            1,
            AppointmentStatus.Confirmed,
            default
        );

        // Assert
        Assert.Equal(AppointmentStatus.Confirmed, result.Status);
        Assert.Equal(2, result.Version);
    }

    [Fact]
    public async Task Import_saves_patient_and_verified_reference_atomically()
    {
        // Arrange
        var connection = Guid.NewGuid();
        xd.SetupGet(x => x.ConnectionId).Returns(connection);
        xd.Setup(x => x.GetCustomerAsync(42, default))
            .ReturnsAsync(new XdCustomer(42, "key", "Ana", null, null, null, false));
        xdLinks
            .Setup(r => r.GetErasedCustomerIdsAsync(context.ClinicId, connection, default))
            .ReturnsAsync(new HashSet<int>());
        repository
            .Setup(r =>
                r.AddPatientAsync(
                    It.IsAny<Patient>(),
                    It.IsAny<ExternalCustomerReference>(),
                    context,
                    default
                )
            )
            .Callback<Patient, ExternalCustomerReference?, ClinicContext, CancellationToken>(
                (patient, reference, _, _) =>
                {
                    patients[patient.Id] = patient;
                    if (reference is not null)
                    {
                        references[patient.Id] = reference;
                    }
                }
            )
            .Returns(Task.CompletedTask);

        // Act
        var result = await service.ImportPatientAsync(context, 42, default);

        // Assert
        var saved = patients[result.Id];
        var reference = references[result.Id];
        Assert.Equal(result.Id, saved.Id);
        Assert.Equal(result.Id, reference.PatientId);
        Assert.Equal(context.ClinicId, reference.ClinicId);
        Assert.Equal(connection, reference.ConnectionId);
        Assert.Equal(42, reference.CustomerId);
        Assert.Equal(Now, reference.VerifiedAt);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Missing_or_inactive_xd_customer_prevents_import(bool inactive)
    {
        // Arrange
        xd.Setup(x => x.GetCustomerAsync(42, default))
            .ReturnsAsync(inactive ? new XdCustomer(42, "key", "Ana", null, null, null, true) : null);

        // Act
        if (inactive)
        {
            await Assert.ThrowsAsync<ConflictException>(() =>
                service.ImportPatientAsync(context, 42, default)
            );
        }
        else
        {
            await Assert.ThrowsAsync<NotFoundException>(() =>
                service.ImportPatientAsync(context, 42, default)
            );
        }

        // Assert
        repository.Verify(
            r =>
                r.AddPatientAsync(
                    It.IsAny<Patient>(),
                    It.IsAny<ExternalCustomerReference?>(),
                    It.IsAny<ClinicContext>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task Xd_outage_does_not_hide_existing_appointment()
    {
        // Arrange
        var b = Booking();
        var connection = Guid.NewGuid();
        repository
            .Setup(r => r.GetAppointmentAsync(context.ClinicId, b.Appointment.Id, default))
            .ReturnsAsync(b.Appointment.ToDto("Ana", "Maria"));
        repository
            .Setup(r => r.GetReferenceAsync(context.ClinicId, b.Patient.Id, default))
            .ReturnsAsync(
                new ExternalCustomerReference(context.ClinicId, b.Patient.Id, connection, 42, "key", Now)
            );
        xd.SetupGet(x => x.ConnectionId).Returns(connection);
        xd.Setup(x => x.GetCustomerAsync(42, default)).ThrowsAsync(new XdUnavailableException());
        repository
            .Setup(r => r.GetPatientAsync(context.ClinicId, b.Patient.Id, default))
            .ReturnsAsync(b.Patient);
        repository
            .Setup(r => r.GetAppointmentPaymentAsync(context.ClinicId, b.Appointment.Id, default))
            .ReturnsAsync((CashMovementView?)null);

        // Act
        var result = await service.GetAppointmentAsync(context.ClinicId, b.Appointment.Id, true, default);

        // Assert
        Assert.Equal(b.Appointment.Id, result.Appointment.Id);
        Assert.Equal("Unavailable", result.Xd.Status);
    }

    [Fact]
    public async Task AddClinicalRecord_persists_record_and_returns_view()
    {
        var patientId = Guid.NewGuid();
        var patient = new Patient(context.ClinicId, "Ana Silva", Now);
        var practitioner = new Practitioner(context.ClinicId, "Dr. João");
        var practitionerId = practitioner.Id;

        repository.Setup(r => r.GetPatientAsync(context.ClinicId, patientId, default)).ReturnsAsync(patient);
        repository
            .Setup(r => r.GetPractitionerAsync(context.ClinicId, practitionerId, default))
            .ReturnsAsync(practitioner);
        repository
            .Setup(r => r.AddClinicalRecordAsync(It.IsAny<ClinicalRecord>(), context.ActorId, default))
            .Returns<ClinicalRecord, string, CancellationToken>(
                (rec, _, _) =>
                {
                    records[rec.Id] = rec;
                    return Task.FromResult(rec);
                }
            );

        var request = new CreateClinicalRecord(
            null,
            practitionerId,
            ClinicalRecordType.Consultation,
            "Primeira Consulta",
            "Anamnese completa realizada sem queixas agudas.",
            "Sem patologia detetada",
            "Manter vigilância anual."
        );

        var result = await service.AddClinicalRecordAsync(context, patientId, request, default);

        Assert.Equal(patientId, result.PatientId);
        Assert.Equal(practitionerId, result.PractitionerId);
        Assert.Equal("Dr. João", result.PractitionerName);
        Assert.Equal("Primeira Consulta", result.Title);
        Assert.Equal("Anamnese completa realizada sem queixas agudas.", result.Notes);
        Assert.Equal(patientId, records[result.Id].PatientId);
        Assert.Equal("Dr. João", records[result.Id].PractitionerName);
    }

    [Fact]
    public async Task Repeating_clinical_creation_returns_the_record_and_rejects_changed_notes_or_patient()
    {
        var patientId = Guid.NewGuid();
        var practitionerId = Guid.NewGuid();
        var request = new CreateClinicalRecord(
            null,
            practitionerId,
            ClinicalRecordType.Consultation,
            "Teste",
            "Notas sintéticas"
        );
        var existing = ClinicalRecord.Create(
            context.ClinicId,
            patientId,
            practitionerId,
            "Profissional",
            request.Type,
            request.Title,
            request.Notes,
            null,
            null,
            false,
            Now,
            Now,
            context.ActorId,
            null
        );
        ClinicalStore(existing);

        var first = await service.AddClinicalRecordAsync(
            context,
            patientId,
            request,
            default,
            "clinical-key"
        );
        var replay = await service.AddClinicalRecordAsync(
            context,
            patientId,
            request,
            default,
            "clinical-key"
        );
        await Assert.ThrowsAsync<ConflictException>(() =>
            service.AddClinicalRecordAsync(
                context,
                patientId,
                request with
                {
                    Notes = "Outras notas",
                },
                default,
                "clinical-key"
            )
        );
        await Assert.ThrowsAsync<ConflictException>(() =>
            service.AddClinicalRecordAsync(context, Guid.NewGuid(), request, default, "clinical-key")
        );

        Assert.Equal(existing.Id, first.Id);
        Assert.Equal(first, replay);
    }

    [Fact]
    public async Task Equivalent_clinical_requests_replay_but_changed_instant_or_diagnosis_conflicts()
    {
        var patientId = Guid.NewGuid();
        var practitionerId = Guid.NewGuid();
        var utcInstant = new DateTimeOffset(2026, 11, 20, 10, 30, 0, TimeSpan.Zero);
        var plusOneInstant = utcInstant.ToOffset(TimeSpan.FromHours(1));
        var canonical = new CreateClinicalRecord(
            null,
            practitionerId,
            ClinicalRecordType.Consultation,
            "Evolução",
            "Notas sintéticas",
            null,
            null,
            false,
            utcInstant
        );
        var equivalent = new CreateClinicalRecord(
            null,
            practitionerId,
            ClinicalRecordType.Consultation,
            "  Evolução  ",
            "  Notas sintéticas  ",
            "   ",
            "",
            false,
            plusOneInstant
        );
        var differentInstant = canonical with { RecordedAt = utcInstant.AddMinutes(1) };
        var differentDiagnosis = canonical with { Diagnosis = "Lombalgia" };
        var existing = ClinicalRecord.Create(
            context.ClinicId,
            patientId,
            practitionerId,
            "Profissional",
            canonical.Type,
            canonical.Title,
            canonical.Notes,
            null,
            null,
            false,
            utcInstant,
            Now,
            context.ActorId,
            null
        );
        ClinicalStore(existing);

        var first = await service.AddClinicalRecordAsync(context, patientId, canonical, default, "norm-key");
        var replay = await service.AddClinicalRecordAsync(
            context,
            patientId,
            equivalent,
            default,
            "norm-key"
        );
        Assert.Equal(existing.Id, first.Id);
        Assert.Equal(first, replay);
        await Assert.ThrowsAsync<ConflictException>(() =>
            service.AddClinicalRecordAsync(context, patientId, differentInstant, default, "norm-key")
        );
        await Assert.ThrowsAsync<ConflictException>(() =>
            service.AddClinicalRecordAsync(context, patientId, differentDiagnosis, default, "norm-key")
        );
    }

    private void ClinicalStore(ClinicalRecord existing)
    {
        var entries = new Dictionary<string, (string Request, ClinicalRecord Record)>();
        repository
            .Setup(r =>
                r.AddIdempotentClinicalRecordAsync(
                    context,
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<Func<Task<ClinicalRecord>>>(),
                    default
                )
            )
            .ReturnsAsync(
                (
                    ClinicContext _,
                    string key,
                    string request,
                    Func<Task<ClinicalRecord>> _,
                    CancellationToken _
                ) =>
                {
                    if (entries.TryGetValue(key, out var saved))
                    {
                        if (saved.Request != request)
                        {
                            throw new ConflictException("Chave repetida com dados diferentes.");
                        }

                        return saved.Record;
                    }

                    entries.Add(key, (request, existing));
                    return existing;
                }
            );
    }

    [Fact]
    public async Task PatientsController_rejects_duplicated_idempotency_key_header_with_domain_error()
    {
        var clinicService = new Mock<IClinicApplicationService>();
        var privacy = new PatientPrivacyService(
            clinicService.Object,
            new Mock<IPatientPrivacyRepository>().Object,
            new Mock<IPatientContactPreferencesPort>().Object,
            new FixedClock(),
            new AgendaAccessContext(),
            new Mock<ISalesRepository>().Object,
            new Mock<ISessionPacksRepository>().Object
        );
        var controller = new PatientsController(clinicService.Object, clinicService.Object, privacy, context)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(
                        new ClaimsIdentity([new Claim(ClaimTypes.Role, "Admin")], "test")
                    ),
                },
            },
        };
        controller.Request.Headers["Idempotency-Key"] = new StringValues(["first-key", "second-key"]);
        var request = new CreateClinicalRecord(
            null,
            Guid.NewGuid(),
            ClinicalRecordType.Evolution,
            "Título",
            "Notas"
        );

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            controller.AddClinicalRecord(Guid.NewGuid(), request, default)
        );
        Assert.Contains("Idempotency-Key", ex.Message);
    }

    [Fact]
    public async Task PatientsController_passes_single_idempotency_key_header_and_rejects_whitespace()
    {
        var patientId = Guid.NewGuid();
        var practitionerId = Guid.NewGuid();
        var request = new CreateClinicalRecord(
            null,
            practitionerId,
            ClinicalRecordType.Evolution,
            "Título",
            "Notas"
        );
        var view = ClinicalRecord
            .Create(
                context.ClinicId,
                patientId,
                practitionerId,
                "Profissional",
                request.Type,
                request.Title,
                request.Notes,
                null,
                null,
                false,
                Now,
                Now,
                context.ActorId
            )
            .ToDto();
        var clinicService = new Mock<IClinicApplicationService>();
        clinicService
            .Setup(s => s.AddClinicalRecordAsync(context, patientId, request, default, "single-key"))
            .ReturnsAsync(view);
        clinicService
            .Setup(s => s.AddClinicalRecordAsync(context, patientId, request, default, "   "))
            .ThrowsAsync(new DomainException("Idempotency-Key: indique entre 1 e 100 caracteres."));
        var privacy = new PatientPrivacyService(
            clinicService.Object,
            new Mock<IPatientPrivacyRepository>().Object,
            new Mock<IPatientContactPreferencesPort>().Object,
            new FixedClock(),
            new AgendaAccessContext(),
            new Mock<ISalesRepository>().Object,
            new Mock<ISessionPacksRepository>().Object
        );
        var controller = new PatientsController(clinicService.Object, clinicService.Object, privacy, context)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(
                        new ClaimsIdentity([new Claim(ClaimTypes.Role, "Admin")], "test")
                    ),
                },
            },
        };

        controller.Request.Headers["Idempotency-Key"] = "single-key";
        var created = await controller.AddClinicalRecord(patientId, request, default);
        Assert.IsType<CreatedResult>(created.Result);

        controller.Request.Headers["Idempotency-Key"] = "   ";
        await Assert.ThrowsAsync<DomainException>(() =>
            controller.AddClinicalRecord(patientId, request, default)
        );
    }

    [Fact]
    public async Task UpdateClinicalRecord_updates_fields_and_persists()
    {
        var patientId = Guid.NewGuid();
        var recordId = Guid.NewGuid();
        var record = ClinicalRecord.Create(
            context.ClinicId,
            patientId,
            Guid.NewGuid(),
            "Dr. João",
            ClinicalRecordType.Consultation,
            "Inicial",
            "Nota inicial",
            null,
            null,
            false,
            Now,
            Now,
            context.ActorId
        );

        repository
            .Setup(r => r.GetClinicalRecordAsync(context.ClinicId, recordId, default))
            .ReturnsAsync(record);
        repository
            .Setup(r => r.UpdateClinicalRecordAsync(record, context.ActorId, default))
            .ReturnsAsync(() =>
            {
                records[record.Id] = record;
                return record;
            });

        var updateReq = new UpdateClinicalRecord(
            ClinicalRecordType.Evolution,
            "Atualizado",
            "Nova nota",
            "Novo diagnóstico",
            "Nova prescrição",
            true,
            1
        );

        var result = await service.UpdateClinicalRecordAsync(
            context,
            patientId,
            recordId,
            updateReq,
            default
        );

        Assert.Equal("Atualizado", result.Title);
        Assert.Equal("Nova nota", result.Notes);
        Assert.True(result.IsConfidential);
        Assert.Equal(ClinicalRecordType.Evolution, result.Type);
        Assert.Equal("Atualizado", records[record.Id].Title);
        Assert.Equal("Nova nota", records[record.Id].Notes);
        Assert.Equal("Novo diagnóstico", records[record.Id].Diagnosis);
        Assert.Equal("Nova prescrição", records[record.Id].Prescription);
    }

    [Fact]
    public async Task GetPatientClinicalTimeline_missing_patient_throws_not_found()
    {
        var patientId = Guid.NewGuid();
        repository
            .Setup(r => r.GetPatientAsync(context.ClinicId, patientId, default))
            .ReturnsAsync((Patient?)null);

        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.GetPatientClinicalTimelineAsync(context, patientId, default)
        );

        repository.Verify(
            r =>
                r.ListClinicalRecordsByPatientAsync(
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.IsAny<bool>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task GetPatientClinicalTimeline_forwards_patient_and_returns_repository_records()
    {
        var patientId = Guid.NewGuid();
        var patient = new Patient(context.ClinicId, "Ana Silva", Now);
        var record = ClinicalRecord.Create(
            context.ClinicId,
            patientId,
            Guid.NewGuid(),
            "Dr. João",
            ClinicalRecordType.Consultation,
            "Inicial",
            "Nota",
            null,
            null,
            false,
            Now,
            Now,
            context.ActorId
        );
        var expected = record.ToDto();

        repository.Setup(r => r.GetPatientAsync(context.ClinicId, patientId, default)).ReturnsAsync(patient);
        repository
            .Setup(r => r.ListClinicalRecordsByPatientAsync(context.ClinicId, patientId, true, default))
            .ReturnsAsync(new List<ClinicalRecordView> { expected });

        var timeline = await service.GetPatientClinicalTimelineAsync(context, patientId, default);

        Assert.Single(timeline);
        Assert.Equal(expected, timeline[0]);
        repository.Verify(
            r => r.ListClinicalRecordsByPatientAsync(context.ClinicId, patientId, true, default),
            Times.Once
        );
    }
}
