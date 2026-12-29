using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Infrastructure.Integrations;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed class StoredEmailAccountSourceTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    // The same envelope the Admin write path produces; the runtime must read it back decrypted.
    private static readonly IntegrationSecretProtection Protection = new(
        new EphemeralDataProtectionProvider()
    );

    private ServiceProvider Provider()
    {
        var services = new ServiceCollection();
        services.AddDbContext<AdminDbContext>(options => options.UseNpgsql(fixture.Connection));
        return services.BuildServiceProvider();
    }

    private static ResendConnectionConfig Account(string apiKey)
    {
        return new ResendConnectionConfig(
            apiKey,
            "no-reply@exemplo.pt",
            "Receção",
            "resposta@exemplo.pt",
            null,
            "whsec_c2VjcmV0bw=="
        );
    }

    private static string Stored(ResendConnectionConfig account, Guid organization)
    {
        return Protection.Protect(
            organization,
            IntegrationConfigSerializer.SerializeResend(account),
            IntegrationProvider.Resend
        );
    }

    [PostgresFact]
    public async Task Loads_the_requested_organization_account_and_ignores_archived_and_other_providers()
    {
        await using var provider = Provider();
        var organizationId = Guid.NewGuid();
        await using (
            var database = new AdminDbContext(
                new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
            )
        )
        {
            var now = DateTimeOffset.UtcNow;
            var organization = new Organization(organizationId, "Email account", null, null, now);
            var other = new Organization(Guid.NewGuid(), "Other email account", null, null, now);
            database.Organizations.AddRange(organization, other);
            database.IntegrationConnections.AddRange(
                Connection(organization.Id, Account("re_selected"), now),
                Connection(other.Id, Account("re_foreign"), now.AddMinutes(5)),
                new IntegrationConnection(
                    Guid.NewGuid(),
                    organization.Id,
                    "XD",
                    IntegrationProvider.Xd,
                    "{}",
                    now.AddMinutes(10)
                )
            );
            var archived = Connection(organization.Id, Account("re_archived"), now.AddMinutes(15));
            archived.Archive();
            database.IntegrationConnections.Add(archived);
            await database.SaveChangesAsync();
        }

        var source = new StoredEmailAccountSource(
            provider.GetRequiredService<IServiceScopeFactory>(),
            Protection
        );
        var loaded = await source.LoadAsync(organizationId, default);

        Assert.NotNull(loaded);
        Assert.Equal("re_selected", loaded.ApiKey);
        Assert.Equal("no-reply@exemplo.pt", loaded.FromEmail);
        Assert.Equal("Receção", loaded.FromName);
        Assert.Equal("resposta@exemplo.pt", loaded.ReplyTo);
        Assert.Null(loaded.BaseUrl);
        Assert.Equal("whsec_c2VjcmV0bw==", loaded.WebhookSigningSecret);
        Assert.Null(await source.LoadAsync(Guid.NewGuid(), default));
        Assert.Null(await source.LoadAsync(Guid.Empty, default));
    }

    [PostgresFact]
    public async Task Stored_but_unreadable_or_plaintext_account_fails_closed_instead_of_using_platform_credentials()
    {
        await using var provider = Provider();
        var brokenId = Guid.NewGuid();
        var plaintextId = Guid.NewGuid();
        await using (
            var database = new AdminDbContext(
                new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
            )
        )
        {
            var now = DateTimeOffset.UtcNow;
            database.Organizations.AddRange(
                new Organization(brokenId, "Broken email account", null, null, now),
                new Organization(plaintextId, "Plaintext email account", null, null, now)
            );
            database.IntegrationConnections.AddRange(
                new IntegrationConnection(
                    Guid.NewGuid(),
                    brokenId,
                    "Broken",
                    IntegrationProvider.Resend,
                    IntegrationSecretProtection.ResendPrefix + "corrupted-payload",
                    now
                ),
                // A raw JSON row bypassed the Admin write path: the runtime must refuse it.
                new IntegrationConnection(
                    Guid.NewGuid(),
                    plaintextId,
                    "Plaintext",
                    IntegrationProvider.Resend,
                    IntegrationConfigSerializer.SerializeResend(Account("re_plaintext")),
                    now
                )
            );
            await database.SaveChangesAsync();
        }

        var source = new StoredEmailAccountSource(
            provider.GetRequiredService<IServiceScopeFactory>(),
            Protection
        );
        await Assert.ThrowsAsync<InvalidOperationException>(() => source.LoadAsync(brokenId, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => source.LoadAsync(plaintextId, default));
    }

    [PostgresFact]
    public async Task Webhook_secrets_collects_only_active_resend_accounts_scoped_to_their_organization()
    {
        await using var provider = Provider();
        var organization = Guid.NewGuid();
        var other = Guid.NewGuid();
        var noSecret = Guid.NewGuid();
        await using (
            var database = new AdminDbContext(
                new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
            )
        )
        {
            var now = DateTimeOffset.UtcNow;
            database.Organizations.AddRange(
                new Organization(organization, "Secrets A", null, null, now),
                new Organization(other, "Secrets B", null, null, now),
                new Organization(noSecret, "Secrets C", null, null, now)
            );
            database.IntegrationConnections.AddRange(
                Connection(organization, Account("re_a") with { WebhookSigningSecret = "whsec_YQ==" }, now),
                Connection(other, Account("re_b") with { WebhookSigningSecret = "whsec_Yg==" }, now),
                Connection(
                    noSecret,
                    new ResendConnectionConfig("re_no_secret", "x@exemplo.pt"),
                    now.AddMinutes(1)
                ),
                new IntegrationConnection(
                    Guid.NewGuid(),
                    organization,
                    "SMS",
                    IntegrationProvider.USendit,
                    "{}",
                    now
                )
            );
            var archived = Connection(
                organization,
                Account("re_archived") with
                {
                    WebhookSigningSecret = "whsec_Yw==",
                },
                now.AddMinutes(2)
            );
            archived.Archive();
            database.IntegrationConnections.Add(archived);
            await database.SaveChangesAsync();
        }

        var secrets = new StoredEmailWebhookSecrets(
            provider.GetRequiredService<IServiceScopeFactory>(),
            Protection
        );
        var loaded = await secrets.LoadAsync(default);

        // The fixture database is shared: every active account is listed scoped to its
        // organization; the archived one never appears.
        Assert.Contains(loaded, x => x.OrganizationId == organization && x.Secret == "whsec_YQ==");
        Assert.Contains(loaded, x => x.OrganizationId == other && x.Secret == "whsec_Yg==");
        Assert.Contains(loaded, x => x.OrganizationId == noSecret && x.Secret is null);
        Assert.DoesNotContain(loaded, x => x.Secret == "whsec_Yw==");
        Assert.All(loaded, x => Assert.NotEqual(Guid.Empty, x.OrganizationId));
    }

    private static IntegrationConnection Connection(
        Guid organization,
        ResendConnectionConfig account,
        DateTimeOffset now
    )
    {
        return new IntegrationConnection(
            Guid.NewGuid(),
            organization,
            "EMAIL",
            IntegrationProvider.Resend,
            Stored(account, organization),
            now
        );
    }
}
