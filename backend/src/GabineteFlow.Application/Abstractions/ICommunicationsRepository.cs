using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Application.Abstractions;

public interface ICommunicationsRepository
{
    Task<CommunicationsSummaryDto> GetSummaryAsync(Guid clinicId, CancellationToken ct);
    Task<IReadOnlyList<CommunicationLogDto>> GetLogsAsync(Guid clinicId, CancellationToken ct);
    Task<IReadOnlyList<CommunicationCampaignDto>> GetCampaignsAsync(Guid clinicId, CancellationToken ct);
}
