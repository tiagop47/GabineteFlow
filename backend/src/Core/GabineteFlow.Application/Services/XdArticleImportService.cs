using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Application.Services;

public sealed class XdArticleImportService(IXdIntegrationService xd, IXdArticleImportRepository repository)
{
    public async Task<XdArticleImportResult> ImportAsync(ClinicContext context, CancellationToken ct)
    {
        var catalog = await xd.GetArticleCatalogAsync(ct);
        if (catalog.ConnectionId == Guid.Empty || catalog.ConnectionId != xd.ConnectionId)
        {
            throw new XdUnavailableException();
        }

        return await repository.ImportAsync(context, catalog, ct);
    }
}
