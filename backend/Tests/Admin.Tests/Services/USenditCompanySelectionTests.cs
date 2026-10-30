using GabineteFlow.Admin.Api.Pages.Integrations;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Tests.Fakes;
using Microsoft.AspNetCore.DataProtection;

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
            new(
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
            new SubscriptionAdminService(repository, TimeProvider.System),
            new IntegrationAdminService(repository, TimeProvider.System, secretProtection: protection)
        );
        var page = new IndexModel(repository, application, protection)
        {
            USenditOrganizationId = connection.OrganizationId,
        };

        await page.OnGetAsync("usendit", default);

        Assert.Equal("company-user", page.USenditUsername);
        Assert.Equal("Company", page.USenditSenderName);
        Assert.Null(page.USenditPassword);
        Assert.All(page.Integrations, item => Assert.DoesNotContain("secret", item.ProviderDetail ?? ""));
    }

    [Fact]
    public async Task Selecting_a_company_loads_only_its_settings_without_returning_its_password()
    {
        var repository = new InMemoryAdminRepository();
        var first = AddCompany(repository, "A", "user-a", "SenderA", "Sandbox");
        var second = AddCompany(repository, "B", "user-b", "SenderB", "Live");
        var page = new IndexModel(repository, new AdminApplicationService(repository, TimeProvider.System))
        {
            USenditOrganizationId = second.OrganizationId,
        };

        await page.OnGetAsync("usendit", default);

        Assert.Equal(second.Id, page.USenditIntegrationId);
        Assert.NotEqual(first.Id, page.USenditIntegrationId);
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
        AddCompany(repository, "A", "user-a", "SenderA", "Live");
        var page = new IndexModel(repository, new AdminApplicationService(repository, TimeProvider.System));

        await page.OnGetAsync("usendit", default);

        Assert.Null(page.USenditIntegrationId);
        Assert.Null(page.USenditOrganizationId);
        Assert.Equal("", page.USenditUsername);
        Assert.Equal("Sandbox", page.USenditMode);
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
            IntegrationConfigSerializer.SerializeUSendit(new(user, "secret", sender, mode, 1, 4, 300, 2000)),
            now
        );
        repository.IntegrationConnections.Add(connection);
        return connection;
    }
}
