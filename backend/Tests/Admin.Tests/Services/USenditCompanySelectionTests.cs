using GabineteFlow.Admin.Api.Pages.Integrations;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Tests.Fakes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace GabineteFlow.Admin.Tests.Services;

public sealed class USenditCompanySelectionTests
{
    [Fact]
    public async Task Encrypted_company_settings_load_without_returning_the_password_to_the_form()
    {
        var protection = new IntegrationSecretProtection(new EphemeralDataProtectionProvider());
        var repository = new InMemoryAdminRepository();
        var connection = AddCompany(repository, "Encrypted", "company-user", "Company", "Sandbox");
        repository.IntegrationConnections.Clear();
        repository.IntegrationConnections.Add(
            new IntegrationConnection(
                connection.Id,
                connection.OrganizationId,
                connection.Name,
                connection.Provider,
                protection.Protect(connection.OrganizationId, connection.EncryptedConfiguration),
                connection.CreatedAt
            )
        );
        var application = new AdminApplicationService(
            repository,
            TimeProvider.System,
            new SubscriptionAdminService(repository, repository, repository, TimeProvider.System),
            new IntegrationAdminService(
                repository,
                repository,
                repository,
                repository,
                repository,
                TimeProvider.System,
                secretProtection: protection
            )
        );
        var page = new IndexModel(new AdminReadService(repository, protection), application);

        await page.OnGetAsync("usendit", default);

        Assert.Equal("company-user", page.USenditUsername);
        Assert.Equal("Company", page.USenditSenderName);
        Assert.Null(page.USenditPassword);
        Assert.All(page.Integrations, item => Assert.DoesNotContain("secret", item.ProviderDetail ?? ""));
    }

    [Fact]
    public async Task Opening_the_form_automatically_loads_the_installed_company_without_its_password()
    {
        var repository = new InMemoryAdminRepository();
        var connection = AddCompany(repository, "B", "user-b", "SenderB", "Live");
        var page = new IndexModel(
            new AdminReadService(repository),
            new AdminApplicationService(repository, TimeProvider.System)
        );

        await page.OnGetAsync("usendit", default);

        Assert.Equal(connection.Id, page.USenditIntegrationId);
        Assert.Equal("B", page.InstallationCompanyName);
        Assert.Equal("user-b", page.USenditUsername);
        Assert.Equal("SenderB", page.USenditSenderName);
        Assert.Equal("Live", page.USenditMode);
        Assert.Equal(300, page.USenditDailyLimitOrg);
        Assert.Null(page.USenditPassword);
    }

    [Fact]
    public async Task Opening_the_form_without_a_company_does_not_choose_someone_elses_account()
    {
        var repository = new InMemoryAdminRepository();
        var page = new IndexModel(
            new AdminReadService(repository),
            new AdminApplicationService(repository, TimeProvider.System)
        );

        await page.OnGetAsync("usendit", default);

        Assert.Null(page.USenditIntegrationId);
        Assert.Null(page.InstallationCompanyName);
        Assert.Equal("Configure primeiro a empresa desta instalação.", page.InstallationCompanyError);
        Assert.Equal("", page.USenditUsername);
        Assert.Equal("Sandbox", page.USenditMode);
    }

    [Fact]
    public async Task An_ambiguous_installation_shows_the_refusal_without_listing_or_writing()
    {
        var repository = new InMemoryAdminRepository();
        var first = AddCompany(repository, "A", "user-a", "SenderA", "Sandbox");
        var second = AddCompany(repository, "B", "user-b", "SenderB", "Sandbox");
        var page = CreatePage(repository);

        await page.OnGetAsync("usendit", default);

        Assert.StartsWith("Esta instalação contém mais de uma empresa.", page.InstallationCompanyError);
        Assert.Empty(page.Integrations);
        Assert.Empty(page.Organizations);
        Assert.Null(page.USenditIntegrationId);
        Assert.Empty(page.USenditUsername);

        Assert.IsType<RedirectToPageResult>(await page.OnPostDeleteAsync(first.Id, default));
        Assert.Equal(page.InstallationCompanyError, page.TempData["Error"]);
        Assert.NotEqual("Archived", first.Status);
    }

    [Theory]
    [InlineData(0, "Configure primeiro a empresa desta instalação.")]
    [InlineData(1, null)]
    [InlineData(2, "Esta instalação contém mais de uma empresa.")]
    public async Task Saves_require_a_single_installation_company(int companyCount, string? error)
    {
        var repository = new InMemoryAdminRepository();
        for (var index = 0; index < companyCount; index++)
        {
            repository.Organizations.Add(
                new Organization(Guid.NewGuid(), $"Empresa {index}", null, null, DateTimeOffset.UtcNow)
            );
        }

        var page = CreatePage(repository);
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        page.HttpContext.RequestServices = services;
        page.USenditUsername = "utilizador-de-teste";
        page.USenditPassword = "palavra-passe-ficticia";
        page.USenditSenderName = "Teste";
        page.ResendApiKey = "re_ficticia";
        page.ResendFromEmail = "teste@example.invalid";
        page.DbUser = "xd_integracao";

        var smsResult = await page.OnPostSaveUSenditAsync(default);
        var smsError = page.TempData["Error"] as string;
        var emailResult = await page.OnPostSaveResendAsync(default);
        var emailError = page.TempData["Error"] as string;
        var xdResult = await page.OnPostSaveAsync(default);
        var xdError = page.TempData["Error"] as string;

        if (error is null)
        {
            Assert.IsType<RedirectToPageResult>(smsResult);
            Assert.IsType<RedirectToPageResult>(emailResult);
            Assert.IsType<RedirectToPageResult>(xdResult);
            var installedCompany = Assert.Single(repository.Organizations);
            Assert.Equal(3, repository.IntegrationConnections.Count);
            Assert.All(
                repository.IntegrationConnections,
                connection => Assert.Equal(installedCompany.Id, connection.OrganizationId)
            );
        }
        else
        {
            Assert.IsType<PageResult>(smsResult);
            Assert.IsType<PageResult>(emailResult);
            Assert.IsType<PageResult>(xdResult);
            Assert.StartsWith(error, smsError);
            Assert.StartsWith(error, emailError);
            Assert.StartsWith(error, xdError);
            Assert.Empty(repository.IntegrationConnections);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task Xd_refuses_blank_users_and_the_server_updates_a_saved_connection_by_id(string blankUser)
    {
        var repository = new InMemoryAdminRepository();
        repository.Organizations.Add(
            new Organization(Guid.NewGuid(), "Empresa", null, null, DateTimeOffset.UtcNow)
        );
        var page = CreatePage(repository);
        page.DbUser = blankUser;

        Assert.IsType<PageResult>(await page.OnPostSaveAsync(default));
        Assert.Equal("Indique o utilizador da base de dados XD.", page.TempData["Error"]);
        Assert.Empty(repository.IntegrationConnections);

        page.DbUser = "xd_integracao";
        page.Password = "palavra-passe-ficticia";
        Assert.IsType<RedirectToPageResult>(await page.OnPostSaveAsync(default));
        var saved = Assert.Single(repository.IntegrationConnections);

        page.IntegrationId = saved.Id;
        page.Name = "XD atualizado";
        page.Password = null;
        Assert.IsType<RedirectToPageResult>(await page.OnPostSaveAsync(default));

        var updated = Assert.Single(repository.IntegrationConnections);
        Assert.Equal(saved.Id, updated.Id);
        Assert.Equal("XD atualizado", updated.Name);
        await page.OnGetAsync("xd", default);
        Assert.Equal("xd_integracao", Assert.Single(page.Integrations).User);
    }

    [Theory]
    [InlineData(0, "Configure primeiro a empresa desta instalação.")]
    [InlineData(2, "Esta instalação contém mais de uma empresa.")]
    public async Task Connection_tests_are_refused_before_contacting_a_provider(
        int companyCount,
        string error
    )
    {
        var repository = new InMemoryAdminRepository();
        for (var index = 0; index < companyCount; index++)
        {
            repository.Organizations.Add(
                new Organization(Guid.NewGuid(), $"Empresa {index}", null, null, DateTimeOffset.UtcNow)
            );
        }

        var page = CreatePage(repository);
        // Unreachable on purpose: a provider attempt would replace the refusal with its own message.
        page.Host = "127.0.0.1";
        page.Port = 1;
        page.Database = "xd_teste";
        page.DbUser = "xd_integracao";
        page.USenditUsername = "utilizador-de-teste";
        page.USenditPassword = "palavra-passe-ficticia";

        Assert.IsType<PageResult>(await page.OnPostTestAsync(default));
        Assert.StartsWith(error, page.TempData["Error"] as string);
        page.TempData.Clear();
        Assert.IsType<PageResult>(await page.OnPostTestUSenditAsync(default));
        Assert.StartsWith(error, page.TempData["Error"] as string);
        Assert.Null(page.TempData["Success"]);
        Assert.Empty(page.Integrations);
    }

    [Fact]
    public async Task Switching_saved_sandbox_account_to_live_saves_with_official_live_endpoint()
    {
        var repository = new InMemoryAdminRepository();
        var org = new Organization(Guid.NewGuid(), "Empresa GoLive", null, null, DateTimeOffset.UtcNow);
        repository.Organizations.Add(org);
        var protection = new IntegrationSecretProtection(new EphemeralDataProtectionProvider());
        var integrations = new IntegrationAdminService(
            repository,
            repository,
            repository,
            repository,
            repository,
            TimeProvider.System,
            secretProtection: protection
        );
        await integrations.ConfigureUSenditIntegrationAsync(
            "actor",
            org.Id,
            null,
            new ConfigureUSenditIntegrationRequest(
                "Gateway SMS",
                "subuser",
                "palavra-passe-ficticia",
                "Clinica",
                "Sandbox",
                1,
                4,
                200,
                1000
            ),
            default
        );

        var application = new AdminApplicationService(
            repository,
            TimeProvider.System,
            new SubscriptionAdminService(repository, repository, repository, TimeProvider.System),
            integrations
        );
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        var page = new IndexModel(new AdminReadService(repository, protection), application)
        {
            PageContext = new PageContext { HttpContext = context },
            TempData = new TempDataDictionary(context, Mock.Of<ITempDataProvider>()),
        };

        await page.OnGetAsync("usendit", default);
        page.USenditMode = "Live";

        var result = await page.OnPostSaveUSenditAsync(default);

        Assert.IsType<RedirectToPageResult>(result);
        Assert.Null(page.TempData["Error"]);
        var stored = Assert.Single(repository.IntegrationConnections);
        var saved = IntegrationConfigSerializer.DeserializeUSendit(
            stored.EncryptedConfiguration,
            org.Id,
            protection
        );
        Assert.NotNull(saved);
        Assert.Equal("Live", saved.Mode);
        Assert.Equal("https://api.usendit.pt/v2/remoteusendit.asmx", saved.Endpoint);
    }

    [Theory]
    [InlineData(nameof(IndexModel.USenditPricePortugal))]
    [InlineData(nameof(IndexModel.USenditPriceInternational))]
    [InlineData(nameof(IndexModel.USenditDailyLimitOrg))]
    [InlineData(nameof(IndexModel.USenditDailyLimitPlatform))]
    public async Task USendit_save_rejects_model_binding_errors_instead_of_saving_defaults(string field)
    {
        var repository = new InMemoryAdminRepository();
        repository.Organizations.Add(
            new Organization(Guid.NewGuid(), "Empresa", null, null, DateTimeOffset.UtcNow)
        );
        var page = CreatePage(repository);
        page.USenditUsername = "utilizador-de-teste";
        page.USenditPassword = "palavra-passe-ficticia";
        page.USenditSenderName = "Clinica";
        page.ModelState.AddModelError(field, "The value '3000000000' is not valid.");

        var result = await page.OnPostSaveUSenditAsync(default);

        Assert.IsType<PageResult>(result);
        Assert.NotNull(page.TempData["Error"]);
        Assert.Null(page.TempData["Success"]);
        Assert.Empty(repository.IntegrationConnections);
    }

    [Theory]
    [InlineData(nameof(IndexModel.Port))]
    [InlineData(nameof(IndexModel.CustomerEntityType))]
    public async Task Xd_save_rejects_model_binding_errors_instead_of_saving_defaults(string field)
    {
        var repository = new InMemoryAdminRepository();
        repository.Organizations.Add(
            new Organization(Guid.NewGuid(), "Empresa", null, null, DateTimeOffset.UtcNow)
        );
        var page = CreatePage(repository);
        page.DbUser = "xd_integracao";
        page.Password = "palavra-passe-ficticia";
        page.ModelState.AddModelError(field, "The value '9999999999' is not valid.");

        var result = await page.OnPostSaveAsync(default);

        Assert.IsType<PageResult>(result);
        Assert.NotNull(page.TempData["Error"]);
        Assert.Null(page.TempData["Success"]);
        Assert.Empty(repository.IntegrationConnections);
    }

    [Fact]
    public async Task Closing_unknown_sms_requires_explicit_server_confirmation()
    {
        var repository = new InMemoryAdminRepository();
        var connection = AddCompany(repository, "Synthetic", "account-a", "TEST", "Sandbox");
        var id = Guid.NewGuid();
        repository.OpenUnknownSms[connection.OrganizationId] = [id];
        var page = CreatePage(repository);
        await page.OnGetAsync("usendit", default);
        await page.OnPostCloseUnknownSmsAsync(page.UnknownSmsConfirmation, false, default);
        Assert.Equal([id], repository.OpenUnknownSms[connection.OrganizationId]);
        Assert.NotNull(page.TempData["Error"]);
        Assert.Null(page.TempData["Success"]);
    }

    private static IndexModel CreatePage(InMemoryAdminRepository repository)
    {
        var protection = new IntegrationSecretProtection(new EphemeralDataProtectionProvider());
        var application = new AdminApplicationService(
            repository,
            TimeProvider.System,
            new SubscriptionAdminService(repository, repository, repository, TimeProvider.System),
            new IntegrationAdminService(
                repository,
                repository,
                repository,
                repository,
                repository,
                TimeProvider.System,
                secretProtection: protection
            )
        );
        var context = new DefaultHttpContext();
        return new IndexModel(new AdminReadService(repository, protection), application)
        {
            PageContext = new PageContext { HttpContext = context },
            TempData = new TempDataDictionary(context, Mock.Of<ITempDataProvider>()),
        };
    }

    private static IntegrationConnection AddCompany(
        InMemoryAdminRepository repository,
        string name,
        string user,
        string sender,
        string mode
    )
    {
        var now = DateTimeOffset.UtcNow;
        var org = new Organization(Guid.NewGuid(), name, null, null, now);
        repository.Organizations.Add(org);
        var connection = new IntegrationConnection(
            Guid.NewGuid(),
            org.Id,
            "Gateway",
            IntegrationProvider.USendit,
            IntegrationConfigSerializer.SerializeUSendit(
                new USenditConnectionConfig(user, "secret", sender, mode, 1, 4, 300, 2000)
            ),
            now
        );
        repository.IntegrationConnections.Add(connection);
        return connection;
    }
}
