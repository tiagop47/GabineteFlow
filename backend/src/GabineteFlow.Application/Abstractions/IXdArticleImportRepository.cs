using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Application.Abstractions;

public interface IXdArticleImportRepository
{
    Task<XdArticleImportResult> ImportAsync(
        ClinicContext context,
        XdArticleCatalog catalog,
        CancellationToken ct
    );
}
