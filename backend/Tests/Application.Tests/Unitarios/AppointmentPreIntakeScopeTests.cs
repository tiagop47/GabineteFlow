using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Abstractions;
using Moq;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class AppointmentPreIntakeScopeTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Colleagues_appointments_and_unknown_ids_both_return_not_found(bool appointmentExists)
    {
        var context = new ClinicContext(Guid.NewGuid(), "employee");
        var appointmentId = Guid.NewGuid();
        var store = new Mock<IPatientPrivacyRepository>();
        store
            .Setup(x => x.GetPreIntakeSnapshotAsync(context.ClinicId, appointmentId, default))
            .ReturnsAsync(
                appointmentExists
                    ? new PreIntakeAppointmentSnapshot(
                        Guid.NewGuid(),
                        Guid.NewGuid(),
                        AppointmentStatus.Confirmed,
                        false,
                        true,
                        null
                    )
                    : null
            );
        var service = new PatientPrivacyService(
            Mock.Of<IClinicApplicationService>(),
            store.Object,
            Mock.Of<IPatientContactPreferencesPort>(),
            TimeProvider.System,
            new AgendaAccessContext { OwnAgendaOnly = true, PractitionerId = Guid.NewGuid() },
            Mock.Of<ISalesRepository>(),
            Mock.Of<ISessionPacksRepository>()
        );

        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.AppointmentPreIntakeAsync(context, appointmentId, admin: false, default)
        );
    }
}
