using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Application.Services;

public sealed class CommunicationsApplicationService(
    ICommunicationsRepository repository,
    GabineteFlow.Communications.ISmsCredits? credits = null
) : ICommunicationsApplicationService
{
    public async Task<CommunicationsSummaryDto> GetSummaryAsync(Guid clinicId, CancellationToken ct)
    {
        var summary = await repository.GetSummaryAsync(clinicId, ct);
        // Internal SMS credits of the organization (Admin › Créditos SMS); null without a wallet.
        if (credits is null)
            return summary;
        var organization = await repository.GetOrganizationIdAsync(clinicId, ct);
        return summary with { SmsCreditsAvailable = await credits.BalanceAsync(organization, ct) };
    }

    public Task<IReadOnlyList<CommunicationLogDto>> GetLogsAsync(Guid clinicId, CancellationToken ct) =>
        repository.GetLogsAsync(clinicId, ct);

    public Task<IReadOnlyList<CommunicationCampaignDto>> GetCampaignsAsync(
        Guid clinicId,
        CancellationToken ct
    ) => repository.GetCampaignsAsync(clinicId, ct);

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
    ) =>
        repository.EnqueueAsync(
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
