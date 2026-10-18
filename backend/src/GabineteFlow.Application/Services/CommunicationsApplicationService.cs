using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Application.Services;

public sealed class CommunicationsApplicationService(ICommunicationsRepository repository) : ICommunicationsApplicationService
{
    public Task<CommunicationsSummaryDto> GetSummaryAsync(Guid clinicId, CancellationToken ct) =>
        repository.GetSummaryAsync(clinicId, ct);

    public Task<IReadOnlyList<CommunicationLogDto>> GetLogsAsync(Guid clinicId, CancellationToken ct) =>
        repository.GetLogsAsync(clinicId, ct);

    public Task<IReadOnlyList<CommunicationCampaignDto>> GetCampaignsAsync(Guid clinicId, CancellationToken ct) =>
        repository.GetCampaignsAsync(clinicId, ct);
}
