using GabineteFlow.Application.Dtos;
using GabineteFlow.Scheduling.SmartScheduling;

namespace GabineteFlow.Application.Abstractions;

public interface ISmartSchedulingService
{
    Task<PagedResult<WaitlistEntryView>> ListAsync(Guid clinic, int page, CancellationToken ct);
    Task<CreatedResourceView> AddAsync(ClinicContext context, AddWaitlistEntry request, CancellationToken ct);
    Task<IReadOnlyList<VacancyView>> VacanciesAsync(Guid clinic, CancellationToken ct);

    Task<IReadOnlyList<WaitlistSuggestion>> SuggestionsAsync(
        Guid clinic,
        Guid vacancyId,
        CancellationToken ct
    );

    Task<CreatedAppointment> ApproveAsync(
        ClinicContext context,
        Guid entryId,
        ApproveWaitlistSuggestion request,
        CancellationToken ct
    );

    Task CancelAsync(ClinicContext context, Guid id, int version, CancellationToken ct);
}
