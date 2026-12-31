using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Enums;

namespace GabineteFlow.Scheduling.Abstractions;

/// <summary>Application-level scheduling operations for appointments.</summary>
public interface IAppointmentApplication
{
    Task<AppointmentSeriesPreviewResponse> PreviewSeriesAsync(
        ClinicContext context,
        PreviewAppointmentSeriesRequest request,
        CancellationToken ct
    );

    Task<CreatedAppointmentSeries> ScheduleSeriesAsync(
        ClinicContext context,
        ScheduleAppointmentSeriesRequest request,
        string key,
        CancellationToken ct
    );

    Task<CreatedAppointment> ScheduleAsync(
        ClinicContext context,
        ScheduleAppointment request,
        string key,
        CancellationToken ct,
        bool onlineRequest = false,
        string? portalOwnerId = null
    );

    Task<AppointmentView> TransitionAsync(
        ClinicContext context,
        Guid id,
        int version,
        AppointmentStatus target,
        CancellationToken ct
    );

    Task<AppointmentView> ApproveOnlineAsync(
        ClinicContext context,
        Guid id,
        int version,
        CancellationToken ct,
        Guid? existingPatientId = null
    );

    Task<AppointmentView> SettleFreeAsync(ClinicContext context, Guid id, int version, CancellationToken ct);

    Task<AppointmentView> RescheduleAsync(
        ClinicContext context,
        Guid id,
        int version,
        RescheduleAppointment request,
        CancellationToken ct
    );

    Task<IReadOnlyList<AppointmentView>> ListAppointmentsAsync(
        Guid clinic,
        string from,
        string to,
        Guid? patient,
        CancellationToken ct
    );
}
