using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Application.Abstractions;

public interface ICommunicationsApplicationService
{
    Task<CommunicationsSummaryDto> GetSummaryAsync(Guid clinicId, CancellationToken ct);
    Task<IReadOnlyList<CommunicationLogDto>> GetLogsAsync(Guid clinicId, CancellationToken ct);
    Task<IReadOnlyList<CommunicationCampaignDto>> GetCampaignsAsync(Guid clinicId, CancellationToken ct);
    Task<Guid> GetOrganizationIdAsync(Guid clinicId, CancellationToken ct);
    Task<OutboxMessageDto> EnqueueAsync(
        Guid clinicId,
        Guid organizationId,
        string channel,
        string recipient,
        string? recipientName,
        string? subject,
        string content,
        string eventKey,
        string? messageType,
        CancellationToken ct
    );
}
