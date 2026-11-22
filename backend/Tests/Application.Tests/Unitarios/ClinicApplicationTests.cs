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
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Primitives;
using Moq;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class ClinicApplicationTests
{
    private readonly Mock<IClinicRepository> repository = new(MockBehavior.Strict);
    private readonly Mock<IXdIntegrationService> xd = new(MockBehavior.Strict);
    private readonly ClinicContext context = new(Guid.NewGuid(), "actor");
    private static readonly DateTimeOffset Now = new(2026, 10, 4, 12, 0, 0, TimeSpan.Zero);
    private readonly ClinicApplication service;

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
        service = new(repository.Object, xd.Object, new FixedClock());
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Create_patient_persists_normalized_values_once_without_contacting_xd(bool customerWrite)
    {
        // Arrange
        xd.SetupGet(x => x.Capabilities).Returns(new XdCapabilities(true, true, customerWrite));
        repository
            .Setup(r => r.AddPatientAsync(It.IsAny<Patient>(), null, context, default))
            .Returns(Task.CompletedTask);

        // Act
        var result = await service.CreatePatientAsync(context, new(" Ana ", " ana@example.com "), default);

        // Assert
        Assert.Equal("Ana", result.Name);
        repository.Verify(
            r =>
                r.AddPatientAsync(
                    It.Is<Patient>(p =>
                        p.Id == result.Id
                        && p.OrganizationId == context.ClinicId
                        && p.Name == "Ana"
                        && p.Email == "ana@example.com"
                        && p.CreatedAt == Now
                    ),
                    null,
                    context,
                    default
                ),
            Times.Once
        );
        repository.Verify(r => r.GetOrganizationIdAsync(context.ClinicId, default), Times.Once);
        repository.VerifyNoOtherCalls();
        xd.VerifyNoOtherCalls();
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
        repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Create_service_persists_correct_values_once()
    {
        // Arrange
        repository
            .Setup(r => r.AddServiceAsync(It.IsAny<Service>(), context.ActorId, default))
            .Returns(Task.CompletedTask);

        // Act
        var result = await service.CreateServiceAsync(context, new(" Consulta ", 45, 35), default);

        // Assert
        repository.Verify(
            r =>
                r.AddServiceAsync(
                    It.Is<Service>(s =>
                        s.Id == result.Id
                        && s.Name == "Consulta"
                        && s.DurationMinutes == 45
                        && s.Price == 35
                        && s.ClinicId == context.ClinicId
                    ),
                    context.ActorId,
                    default
                ),
            Times.Once
        );
        repository.VerifyNoOtherCalls();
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
        repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Create_practitioner_persists_correct_values_once()
    {
        // Arrange
        repository
            .Setup(r => r.AddPractitionerAsync(It.IsAny<Practitioner>(), context.ActorId, default))
            .Returns(Task.CompletedTask);

        // Act
        var result = await service.CreatePractitionerAsync(context, new(" Maria "), default);

        // Assert
        repository.Verify(
            r =>
                r.AddPractitionerAsync(
                    It.Is<Practitioner>(p =>
                        p.Id == result.Id && p.ClinicId == context.ClinicId && p.Name == "Maria"
                    ),
                    context.ActorId,
                    default
                ),
            Times.Once
        );
        repository.VerifyNoOtherCalls();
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
        repository.Verify(r => r.GetPatientAsync(context.ClinicId, id, default), Times.Once);
        repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Workspace_update_normalizes_values_and_preserves_concurrency_fields()
    {
        // Arrange
        var request = new UpdateWorkspace(" Novo ", "UTC", "Anterior", "Europe/Lisbon");
        repository
            .Setup(r => r.UpdateWorkspaceAsync(context, It.IsAny<UpdateWorkspace>(), default))
            .ReturnsAsync(new WorkspaceView(context.ClinicId, "Novo", "UTC"));

        // Act
        var result = await service.UpdateWorkspaceAsync(context, request, default);

        // Assert
        Assert.Equal("Novo", result.Name);
        repository.Verify(
            r =>
                r.UpdateWorkspaceAsync(
                    context,
                    It.Is<UpdateWorkspace>(x =>
                        x.Name == "Novo"
                        && x.TimeZone == "UTC"
                        && x.OriginalName == "Anterior"
                        && x.OriginalTimeZone == "Europe/Lisbon"
                    ),
                    default
                ),
            Times.Once
        );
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
    public async Task Schedule_builds_and_persists_snapshot_inside_locked_repository_call()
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
                    It.Is<string>(hash => hash.Length == 64),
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
        // No stale pre-reads outside AddAppointmentAsync: participants are loaded inside the repository transaction.
        repository.Verify(r => r.ReplayAsync(context, "key", It.IsAny<string>(), default), Times.Once);
        repository.Verify(
            r =>
                r.AddAppointmentAsync(
                    context,
                    b.Patient.Id,
                    b.Service.Id,
                    b.Practitioner.Id,
                    "key",
                    It.Is<string>(hash => hash.Length == 64),
                    It.IsAny<Func<Patient, Service, Practitioner, Appointment>>(),
                    default
                ),
            Times.Once
        );
        repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Replay_returns_existing_appointment_without_adding_or_loading_participants()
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
        repository.Verify(r => r.ReplayAsync(context, "key", It.IsAny<string>(), default), Times.Once);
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
        repository.VerifyNoOtherCalls();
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
        repository.Verify(r => r.ReplayAsync(context, "key", It.IsAny<string>(), default), Times.Once);
        repository.Verify(
            r =>
                r.AddAppointmentAsync(
                    context,
                    b.Patient.Id,
                    b.Service.Id,
                    b.Practitioner.Id,
                    "key",
                    It.IsAny<string>(),
                    It.IsAny<Func<Patient, Service, Practitioner, Appointment>>(),
                    default
                ),
            Times.Once
        );
        repository.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("duration")]
    [InlineData("price")]
    [InlineData("date")]
    [InlineData("patient")]
    [InlineData("notes")]
    public async Task Invalid_booking_does_not_even_query_replay(string invalid)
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
                r.ReplayAsync(
                    It.IsAny<ClinicContext>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
        repository.VerifyNoOtherCalls();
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
        repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Transition_delegates_expected_version_and_domain_change()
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
        repository.Verify(
            r =>
                r.UpdateAppointmentAsync(
                    context,
                    b.Appointment.Id,
                    1,
                    It.IsAny<Action<Appointment>>(),
                    "Appointment.Confirmed",
                    default
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task Import_saves_patient_and_verified_reference_atomically()
    {
        // Arrange
        var connection = Guid.NewGuid();
        xd.SetupGet(x => x.ConnectionId).Returns(connection);
        xd.Setup(x => x.GetCustomerAsync(42, default))
            .ReturnsAsync(new XdCustomer(42, "key", "Ana", null, null, null, false));
        repository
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
            .Returns(Task.CompletedTask);

        // Act
        var result = await service.ImportPatientAsync(context, 42, default);

        // Assert
        repository.Verify(
            r =>
                r.AddPatientAsync(
                    It.Is<Patient>(p => p.Id == result.Id),
                    It.Is<ExternalCustomerReference>(x =>
                        x.PatientId == result.Id
                        && x.ClinicId == context.ClinicId
                        && x.ConnectionId == connection
                        && x.CustomerId == 42
                        && x.VerifiedAt == Now
                    ),
                    context,
                    default
                ),
            Times.Once
        );
        xd.Verify(x => x.GetCustomerAsync(42, default), Times.Once);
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
            await Assert.ThrowsAsync<ConflictException>(() =>
                service.ImportPatientAsync(context, 42, default)
            );
        else
            await Assert.ThrowsAsync<NotFoundException>(() =>
                service.ImportPatientAsync(context, 42, default)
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
        repository.VerifyNoOtherCalls();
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
            .Returns<ClinicalRecord, string, CancellationToken>((rec, _, _) => Task.FromResult(rec));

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
        repository.Verify(
            r =>
                r.AddClinicalRecordAsync(
                    It.Is<ClinicalRecord>(c => c.PatientId == patientId && c.PractitionerName == "Dr. João"),
                    context.ActorId,
                    default
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task Clinical_creation_passes_stable_fingerprints_and_returns_the_existing_record()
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
        var fingerprints = new List<(string Key, string Request)>();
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
            .Callback<ClinicContext, string, string, Func<Task<ClinicalRecord>>, CancellationToken>(
                (_, key, hash, _, _) => fingerprints.Add((key, hash))
            )
            .ReturnsAsync(existing);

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
        await service.AddClinicalRecordAsync(
            context,
            patientId,
            request with
            {
                Notes = "Outras notas",
            },
            default,
            "clinical-key"
        );
        await service.AddClinicalRecordAsync(context, Guid.NewGuid(), request, default, "clinical-key");

        Assert.Equal(existing.Id, first.Id);
        Assert.Equal(first, replay);
        Assert.Equal(fingerprints[0], fingerprints[1]);
        Assert.All(fingerprints, pair => Assert.Equal(fingerprints[0].Key, pair.Key));
        Assert.NotEqual(fingerprints[0].Request, fingerprints[2].Request);
        Assert.NotEqual(fingerprints[0].Request, fingerprints[3].Request);
        Assert.All(
            fingerprints,
            pair =>
            {
                Assert.Matches("^[0-9A-F]{64}$", pair.Key);
                Assert.Matches("^[0-9A-F]{64}$", pair.Request);
            }
        );
    }

    [Fact]
    public async Task Clinical_creation_request_hash_normalizes_whitespace_empty_optionals_and_recorded_at_offset()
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
        var hashes = new List<string>();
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
            .Callback<ClinicContext, string, string, Func<Task<ClinicalRecord>>, CancellationToken>(
                (_, _, hash, _, _) => hashes.Add(hash)
            )
            .ReturnsAsync(existing);

        await service.AddClinicalRecordAsync(context, patientId, canonical, default, "norm-key");
        await service.AddClinicalRecordAsync(context, patientId, equivalent, default, "norm-key");
        await service.AddClinicalRecordAsync(context, patientId, differentInstant, default, "norm-key");
        await service.AddClinicalRecordAsync(context, patientId, differentDiagnosis, default, "norm-key");

        Assert.Equal(hashes[0], hashes[1]);
        Assert.NotEqual(hashes[0], hashes[2]);
        Assert.NotEqual(hashes[0], hashes[3]);
    }

    [Fact]
    public async Task PatientsController_rejects_duplicated_idempotency_key_header_with_domain_error()
    {
        var clinicService = new Mock<IClinicApplicationService>(MockBehavior.Strict);
        var privacy = new PatientPrivacyService(
            clinicService.Object,
            new Mock<IPatientPrivacyRepository>(MockBehavior.Strict).Object,
            new Mock<IRecipientPreferencesService>(MockBehavior.Strict).Object,
            new FixedClock(),
            new AgendaAccessContext(),
            new Mock<ISalesRepository>(MockBehavior.Strict).Object,
            new Mock<ISessionPacksRepository>(MockBehavior.Strict).Object
        );
        var controller = new PatientsController(clinicService.Object, privacy, context)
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
        clinicService.VerifyNoOtherCalls();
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
        var clinicService = new Mock<IClinicApplicationService>(MockBehavior.Strict);
        clinicService
            .Setup(s => s.AddClinicalRecordAsync(context, patientId, request, default, "single-key"))
            .ReturnsAsync(view);
        clinicService
            .Setup(s => s.AddClinicalRecordAsync(context, patientId, request, default, "   "))
            .ThrowsAsync(new DomainException("Idempotency-Key: indique entre 1 e 100 caracteres."));
        var privacy = new PatientPrivacyService(
            clinicService.Object,
            new Mock<IPatientPrivacyRepository>(MockBehavior.Strict).Object,
            new Mock<IRecipientPreferencesService>(MockBehavior.Strict).Object,
            new FixedClock(),
            new AgendaAccessContext(),
            new Mock<ISalesRepository>(MockBehavior.Strict).Object,
            new Mock<ISessionPacksRepository>(MockBehavior.Strict).Object
        );
        var controller = new PatientsController(clinicService.Object, privacy, context)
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
            .ReturnsAsync(record);

        var updateReq = new UpdateClinicalRecord(
            ClinicalRecordType.Evolution,
            "Atualizado",
            "Nova nota",
            "Novo diagnóstico",
            "Nova prescrição",
            true,
            Version: 1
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
        repository.Verify(r => r.UpdateClinicalRecordAsync(record, context.ActorId, default), Times.Once);
    }

    [Fact]
    public async Task GetPatientClinicalTimeline_returns_records_ordered()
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

        repository.Setup(r => r.GetPatientAsync(context.ClinicId, patientId, default)).ReturnsAsync(patient);
        repository
            .Setup(r => r.ListClinicalRecordsByPatientAsync(context.ClinicId, patientId, true, default))
            .ReturnsAsync(new List<ClinicalRecordView> { record.ToDto() });

        var timeline = await service.GetPatientClinicalTimelineAsync(context, patientId, default);

        Assert.Single(timeline);
        Assert.Equal("Inicial", timeline[0].Title);
    }
}
