using GabineteFlow.Application.Dtos;
using GabineteFlow.Scheduling.SmartScheduling;
using GabineteFlow.Scheduling.SmartScheduling.Matching;

namespace GabineteFlow.Application.Abstractions;

public interface ISmartSchedulingRepository
{
    Task<PagedResult<WaitlistEntryView>> ListAsync(Guid clinic, int page, CancellationToken ct);

    Task<int> GetServiceDurationForPatientAsync(
        Guid clinic,
        Guid organization,
        Guid patientId,
        Guid serviceId,
        CancellationToken ct
    );

    Task<string?> GetActivePatientEmailAsync(
        Guid clinic,
        Guid organization,
        Guid patientId,
        CancellationToken ct
    );

    Task AddAsync(ClinicContext context, WaitlistEntry entry, CancellationToken ct);

    Task<IReadOnlyList<VacancyView>> ListVacanciesAsync(
        Guid clinic,
        Guid[] activePractitioners,
        CancellationToken ct
    );

    Task<AppointmentVacancy> GetVacancyAsync(
        Guid clinic,
        Guid vacancyId,
        Guid[] activePractitioners,
        CancellationToken ct
    );

    Task<IReadOnlyList<WaitlistCandidateDetails>> ListCandidatesAsync(
        AppointmentVacancy vacancy,
        CancellationToken ct
    );

    Task<IReadOnlyList<WaitlistOfferDetails>> ListOffersAsync(
        Guid clinic,
        Guid? vacancyId,
        CancellationToken ct,
        bool pendingOnly = false
    );

    Task<WaitlistOfferDetails> CreateOfferAsync(
        ClinicContext context,
        Guid entryId,
        int version,
        Func<WaitlistEntry, CancellationToken, Task<WaitlistOffer>> create,
        CancellationToken ct
    );

    Task<WaitlistOffer> RecordDeliveryAsync(
        Guid clinic,
        Guid offerId,
        Action<WaitlistOffer> record,
        CancellationToken ct
    );

    Task CancelOfferAsync(ClinicContext context, Guid offerId, CancellationToken ct);

    Task<Guid?> GetAppointmentEquipmentAsync(Guid clinic, Guid appointmentId, CancellationToken ct);

    /// <summary>
    /// Locks and version-checks the entry before invoking <paramref name="schedule"/>. The callback's
    /// IAppointmentApplication.ScheduleAsync must share this transaction. Commit the booking, entry
    /// consumption and audit together only after the callback succeeds. Any failure rolls them all back.
    /// </summary>
    Task<CreatedAppointment> ApproveAtomicallyAsync(
        ClinicContext context,
        Guid entryId,
        Guid vacancyId,
        int version,
        Func<WaitlistEntry, CancellationToken, Task<CreatedAppointment>> schedule,
        CancellationToken ct
    );

    Task CancelAsync(ClinicContext context, Guid id, int version, CancellationToken ct);
}

public sealed record WaitlistCandidateDetails(
    WaitlistEntry Entry,
    int DurationMinutes,
    Guid? EquipmentId,
    string Name,
    string? Phone,
    string? Email = null
);

public sealed record WaitlistOfferDetails(
    WaitlistOffer Offer,
    string ClinicName,
    string TimeZone,
    string ServiceName,
    string PractitionerName
);
