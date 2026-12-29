using GabineteFlow.Admin.Api.Pages.Organizations;
using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Exceptions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace GabineteFlow.Admin.Tests.Services;

public sealed class AdminFormErrorTests
{
    [Fact]
    public async Task Xd_probe_returns_safe_feedback_when_connection_options_cannot_be_built()
    {
        var repository = Mock.Of<IAdminRepository>();
        var service = new IntegrationAdminService(
            repository,
            repository,
            repository,
            repository,
            repository,
            TimeProvider.System,
            xdConnectionTester: new GabineteFlow.Admin.Core.Persistence.MySqlXdConnectionTester()
        );
        var request = new ConfigureXdIntegrationRequest("Teste", null!, 3308, "xd", "fake-user", null, 0);

        var result = await service.TestXdIntegrationAsync(request, default);

        Assert.False(result.Success);
        Assert.Equal(
            "Não foi possível ligar ao XD. Verifique os dados de ligação e tente novamente.",
            result.Message
        );
    }

    [Fact]
    public async Task Subscription_form_replaces_a_repository_exception_with_a_reference()
    {
        var repository = new Mock<IAdminRepository>();
        var organizationId = Guid.NewGuid();
        repository
            .Setup(x => x.ExecuteInTransactionAsync(It.IsAny<Func<Task>>(), It.IsAny<CancellationToken>()))
            .Returns((Func<Task> operation, CancellationToken _) => operation());
        repository
            .Setup(x => x.GetSubscriptionForUpdateAsync(organizationId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(
                new InvalidOperationException(
                    "Dados clínicos fictícios contact@example.invalid",
                    new TimeoutException("Falha do fornecedor para +351912345678")
                )
            );
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var context = new DefaultHttpContext
        {
            RequestServices = services,
            TraceIdentifier = "test-reference",
        };
        var page = new IndexModel(
            new AdminReadService(repository.Object),
            new AdminApplicationService(repository.Object, TimeProvider.System),
            TimeProvider.System
        )
        {
            PageContext = new PageContext { HttpContext = context },
            TempData = new TempDataDictionary(context, Mock.Of<ITempDataProvider>()),
        };

        await page.OnPostSuspendAsync(organizationId, null, default);

        Assert.Equal(
            "Não foi possível suspender a subscrição. Referência test-reference.",
            page.TempData["Error"]
        );
    }

    [Fact]
    public async Task Accounts_rename_reports_organization_name_error_instead_of_leader_message()
    {
        var organizationId = Guid.NewGuid();
        var organization = new Organization(
            organizationId,
            "Gabinete Exemplo",
            "Exemplo",
            null,
            DateTimeOffset.UtcNow
        );
        var repository = new Mock<IAdminRepository>();
        repository
            .Setup(x =>
                x.ExecuteInTransactionAsync(It.IsAny<Func<Task<bool>>>(), It.IsAny<CancellationToken>())
            )
            .Returns((Func<Task<bool>> operation, CancellationToken _) => operation());
        repository
            .Setup(x => x.GetOrganizationAsync(organizationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(organization);
        repository.Setup(x => x.ListOrganizationsAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services, TraceIdentifier = "rename-ref" };
        var page = new AccountsModel(
            null!,
            new AdminReadService(repository.Object),
            new AdminApplicationService(repository.Object, TimeProvider.System)
        )
        {
            PageContext = new PageContext { HttpContext = context },
            TempData = new TempDataDictionary(context, Mock.Of<ITempDataProvider>()),
        };

        await page.OnPostRenameAsync(organizationId, new string('A', 200), default);

        Assert.Equal(
            "Não foi possível guardar o nome da organização. Referência rename-ref.",
            page.TempData["Error"]
        );
    }

    [Fact]
    public async Task Support_contact_save_turns_a_lost_concurrency_race_into_the_friendly_409()
    {
        var organization = new Organization(Guid.NewGuid(), "Empresa", null, null, DateTimeOffset.UtcNow);
        var view = new OrganizationView(
            organization.Id,
            organization.LegalName,
            null,
            null,
            organization.Status,
            organization.CreatedAt
        );
        var repository = new Mock<IAdminRepository>();
        repository.Setup(x => x.ListOrganizationsAsync(It.IsAny<CancellationToken>())).ReturnsAsync([view]);
        repository
            .Setup(x => x.GetOrganizationAsync(organization.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(organization);
        repository
            .Setup(x =>
                x.ExecuteInTransactionAsync(It.IsAny<Func<Task<bool>>>(), It.IsAny<CancellationToken>())
            )
            .ThrowsAsync(
                new AdminConflictException("A empresa foi alterada entretanto. Recarregue a página e repita.")
            );
        var context = new DefaultHttpContext();
        var page = new SupportModel(
            new AdminReadService(repository.Object),
            new AdminApplicationService(repository.Object, TimeProvider.System)
        )
        {
            PageContext = new PageContext { HttpContext = context },
            Version = 1,
            DisplayName = "Suporte",
            Phone = "912345678",
        };

        await page.OnPostAsync(default);

        Assert.Equal(StatusCodes.Status409Conflict, context.Response.StatusCode);
        Assert.Equal("A empresa foi alterada entretanto. Recarregue a página e repita.", page.Error);
        Assert.Null(page.Phone);
    }
}
