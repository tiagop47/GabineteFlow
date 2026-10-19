using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Application.Abstractions;

public interface IMessageTemplateRepository
{
    Task<IReadOnlyList<MessageTemplateView>> ListAsync(Guid clinic, CancellationToken ct);
    Task<MessageTemplateView> CreateAsync(
        ClinicContext context,
        SaveMessageTemplate request,
        CancellationToken ct
    );
    Task<MessageTemplateView> UpdateAsync(
        ClinicContext context,
        Guid id,
        SaveMessageTemplate request,
        CancellationToken ct
    );
}
