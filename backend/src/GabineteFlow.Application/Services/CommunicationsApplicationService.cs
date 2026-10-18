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

    public Task<Guid> GetOrganizationIdAsync(Guid clinicId, CancellationToken ct) =>
        repository.GetOrganizationIdAsync(clinicId, ct);

    public Task<OutboxMessageDto> EnqueueAsync(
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
    ) => repository.EnqueueAsync(
        clinicId,
        organizationId,
        channel,
        recipient,
        recipientName,
        subject,
        content,
        eventKey,
        messageType,
        ct
    );
}
