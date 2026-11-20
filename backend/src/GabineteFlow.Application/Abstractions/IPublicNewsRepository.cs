using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;

namespace GabineteFlow.Application.Abstractions;

public interface IPublicNewsRepository
{
    Task<IReadOnlyList<PublicNews>> ListAsync(Guid clinic, CancellationToken ct);

    Task<PublicNews?> GetAsync(Guid clinic, Guid id, CancellationToken ct);

    Task AddAsync(PublicNews news, ClinicContext context, DateTimeOffset now, CancellationToken ct);

    Task SaveAsync(
        PublicNews news,
        string auditAction,
        ClinicContext context,
        DateTimeOffset now,
        CancellationToken ct
    );
}
