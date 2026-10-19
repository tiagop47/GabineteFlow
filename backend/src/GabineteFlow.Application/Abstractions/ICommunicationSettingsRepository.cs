using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Application.Abstractions;

public interface ICommunicationSettingsRepository
{
    Task<CommunicationSettingsView> GetAsync(Guid clinic, CancellationToken ct);
    Task<CommunicationSettingsView> SaveAsync(ClinicContext context, SaveCommunicationSettings request, CancellationToken ct);
}
