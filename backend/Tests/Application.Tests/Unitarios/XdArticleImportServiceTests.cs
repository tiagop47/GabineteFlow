using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Exceptions;
using Moq;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class XdArticleImportServiceTests
{
    [Fact]
    public async Task Source_failure_never_reaches_local_persistence()
    {
        var source = new Mock<IXdIntegrationService>(MockBehavior.Strict);
        var repository = new Mock<IXdArticleImportRepository>(MockBehavior.Strict);
        source
            .Setup(x => x.GetArticleCatalogAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new XdUnavailableException());
        await Assert.ThrowsAsync<XdUnavailableException>(() =>
            new XdArticleImportService(source.Object, repository.Object).ImportAsync(
                new ClinicContext(Guid.NewGuid(), "actor"),
                default
            )
        );
        repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Snapshot_from_another_connection_is_never_persisted()
    {
        var source = new Mock<IXdIntegrationService>(MockBehavior.Strict);
        var repository = new Mock<IXdArticleImportRepository>(MockBehavior.Strict);
        source.SetupGet(x => x.ConnectionId).Returns(Guid.NewGuid());
        source
            .Setup(x => x.GetArticleCatalogAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new XdArticleCatalog(Guid.NewGuid(), [], [], new HashSet<string>(), 0));
        await Assert.ThrowsAsync<XdUnavailableException>(() =>
            new XdArticleImportService(source.Object, repository.Object).ImportAsync(
                new ClinicContext(Guid.NewGuid(), "actor"),
                default
            )
        );
        repository.VerifyNoOtherCalls();
    }
}
