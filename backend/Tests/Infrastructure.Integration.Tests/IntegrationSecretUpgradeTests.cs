using System.Data.Common;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Commercial;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure.Integrations;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed class IntegrationSecretUpgradeTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private AdminDbContext Database(params IInterceptor[] interceptors)
    {
        return new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>()
                .UseNpgsql(fixture.Connection)
                .AddInterceptors(interceptors)
                .Options
        );
    }

    private static IntegrationSecretProtection Protection()
    {
        return new IntegrationSecretProtection(new EphemeralDataProtectionProvider());
    }

    [PostgresFact]
    public async Task Xd_legacy_upgrade_preserves_state_and_runtime_reads_only_with_the_right_key()
    {
        await using var database = Database();
        var organization = Organization();
        var establishment = new Establishment(
            Guid.NewGuid(),
            organization.Id,
            "XD test",
            "Europe/Lisbon",
            DateTimeOffset.UtcNow
        );
        var raw = IntegrationConfigSerializer.Serialize(
            new XdConnectionConfig("xd.internal", 3308, "xd", "reader", "xd-test-secret", 1)
        );
        var connection = new IntegrationConnection(
            Guid.NewGuid(),
            organization.Id,
            "XD test",
            IntegrationProvider.Xd,
            raw,
            DateTimeOffset.UtcNow
        );
        connection.MarkVerified(new DateTimeOffset(2026, 10, 1, 10, 0, 0, TimeSpan.Zero));
        database.Organizations.Add(organization);
        database.Establishments.Add(establishment);
        database.IntegrationConnections.Add(connection);
        database.EstablishmentIntegrations.Add(new EstablishmentIntegration(establishment.Id, connection.Id));
        await database.SaveChangesAsync();
        var protection = Protection();
        var upgrade = new IntegrationSecretUpgradeService(database, protection);
        Assert.Equal(1, await upgrade.ProtectLegacyAsync(default));
        Assert.Equal(0, await upgrade.ProtectLegacyAsync(default));
        var stored = await database
            .IntegrationConnections.AsNoTracking()
            .SingleAsync(x => x.Id == connection.Id);
        Assert.StartsWith(IntegrationSecretProtection.XdPrefix, stored.EncryptedConfiguration);
        Assert.DoesNotContain("xd-test-secret", stored.EncryptedConfiguration);
        Assert.Equal(connection.Status, stored.Status);
        Assert.Equal(connection.LastVerifiedAt, stored.LastVerifiedAt);
        Assert.Equal(
            raw,
            protection.Read(organization.Id, stored.EncryptedConfiguration, IntegrationProvider.Xd)
        );

        bool Configured(IntegrationSecretProtection keys)
        {
            using var provider = new ServiceCollection()
                .AddScoped(_ => Database())
                .AddSingleton<IOrganizationModules>(new FixedXdModules(organization.Id, true))
                .AddSingleton(keys)
                .BuildServiceProvider();
            var reader = new EstablishmentXdService(
                new ClinicContext(establishment.Id, "test"),
                provider.GetRequiredService<IServiceScopeFactory>(),
                NullLoggerFactory.Instance,
                NullLogger<EstablishmentXdService>.Instance
            );
            return reader.Capabilities.Configured;
        }

        Assert.True(Configured(protection));
        Assert.False(Configured(Protection()));
    }

    [PostgresFact]
    public async Task Archived_xd_connection_still_mapped_to_establishment_is_not_used_for_reads_or_writes()
    {
        await using var database = Database();
        var organization = Organization();
        var establishment = new Establishment(
            Guid.NewGuid(),
            organization.Id,
            "XD archived test",
            "Europe/Lisbon",
            DateTimeOffset.UtcNow
        );
        var connection = new IntegrationConnection(
            Guid.NewGuid(),
            organization.Id,
            "XD archived",
            IntegrationProvider.Xd,
            IntegrationConfigSerializer.Serialize(
                new XdConnectionConfig("xd.invalid", 3308, "xd", "test-user", "xd-test-secret", 1, true)
            ),
            DateTimeOffset.UtcNow
        );
        connection.MarkVerified(new DateTimeOffset(2026, 10, 1, 10, 0, 0, TimeSpan.Zero));
        database.Organizations.Add(organization);
        database.Establishments.Add(establishment);
        database.IntegrationConnections.Add(connection);
        database.EstablishmentIntegrations.Add(new EstablishmentIntegration(establishment.Id, connection.Id));
        await database.SaveChangesAsync();
        using var provider = new ServiceCollection()
            .AddScoped(_ => Database())
            .AddSingleton<IOrganizationModules>(new FixedXdModules(organization.Id, true))
            .AddSingleton(Protection())
            .BuildServiceProvider();

        EstablishmentXdService ResolveXd()
        {
            return new EstablishmentXdService(
                new ClinicContext(establishment.Id, "test"),
                provider.GetRequiredService<IServiceScopeFactory>(),
                NullLoggerFactory.Instance,
                NullLogger<EstablishmentXdService>.Instance
            );
        }

        var active = ResolveXd();
        Assert.True(active.Capabilities.CustomerRead);
        Assert.True(active.Capabilities.CustomerWrite);
        Assert.Equal(connection.Id, active.ConnectionId);

        // Admin archive keeps the establishment mapping.
        connection.Archive();
        await database.SaveChangesAsync();

        var xd = ResolveXd();
        Assert.False(xd.Capabilities.Configured);
        Assert.False(xd.Capabilities.CustomerRead);
        Assert.False(xd.Capabilities.CustomerWrite);
        Assert.Equal(Guid.Empty, xd.ConnectionId);
        await Assert.ThrowsAsync<XdNotConfiguredException>(() => xd.SearchCustomersAsync("Ana", 0, default));
        await Assert.ThrowsAsync<XdNotConfiguredException>(() =>
            xd.WriteCustomerContactAsync(7, "C7", XdContactField.Email, null, "ana@exemplo.pt", default)
        );
    }

    [PostgresFact]
    public async Task Revoked_xd_module_disables_establishment_xd_and_cash_reconciliation()
    {
        await using var database = Database();
        var organization = Organization();
        var establishment = new Establishment(
            Guid.NewGuid(),
            organization.Id,
            "XD licence test",
            "Europe/Lisbon",
            DateTimeOffset.UtcNow
        );
        var connection = new IntegrationConnection(
            Guid.NewGuid(),
            organization.Id,
            "XD licence",
            IntegrationProvider.Xd,
            IntegrationConfigSerializer.Serialize(
                new XdConnectionConfig("xd.invalid", 3308, "xd", "test-user", "xd-test-secret", 1, true)
            ),
            DateTimeOffset.UtcNow
        );
        connection.MarkVerified(new DateTimeOffset(2026, 10, 1, 10, 0, 0, TimeSpan.Zero));
        database.Organizations.Add(organization);
        database.Establishments.Add(establishment);
        database.IntegrationConnections.Add(connection);
        database.EstablishmentIntegrations.Add(new EstablishmentIntegration(establishment.Id, connection.Id));
        await database.SaveChangesAsync();

        var licensed = new FixedXdModules(organization.Id, true);
        using var provider = new ServiceCollection()
            .AddScoped(_ => Database())
            .AddSingleton<IOrganizationModules>(licensed)
            .AddSingleton(Protection())
            .BuildServiceProvider();

        EstablishmentXdService ResolveXd()
        {
            return new EstablishmentXdService(
                new ClinicContext(establishment.Id, "test"),
                provider.GetRequiredService<IServiceScopeFactory>(),
                NullLoggerFactory.Instance,
                NullLogger<EstablishmentXdService>.Instance
            );
        }

        var active = ResolveXd();
        Assert.True(active.Capabilities.Configured);
        Assert.True(active.Capabilities.Documents);
        Assert.Equal(connection.Id, active.ConnectionId);

        // Revoking XdSync turns the establishment XD service unavailable even while the connection stays active.
        licensed.Licensed = false;
        var revoked = ResolveXd();
        Assert.False(revoked.Capabilities.Configured);
        Assert.False(revoked.Capabilities.Documents);
        Assert.Equal(Guid.Empty, revoked.ConnectionId);
        await Assert.ThrowsAsync<XdNotConfiguredException>(() =>
            revoked.GetDailyTotalsAsync(new DateOnly(2026, 10, 22), default)
        );

        var workspace = new Mock<IWorkspaceCatalogRepository>();
        workspace
            .Setup(x => x.GetWorkspaceAsync(establishment.Id, default))
            .ReturnsAsync(new WorkspaceView(establishment.Id, "XD licence test", "Europe/Lisbon"));
        var cash = new Mock<ICashRegisterRepository>();
        cash
            .Setup(x =>
                x.ListCashMovementsAsync(
                    establishment.Id,
                    new DateOnly(2026, 10, 22),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<DateTimeOffset>(),
                    default
                )
            )
            .ReturnsAsync([
                new CashMovementView(
                    Guid.NewGuid(),
                    null,
                    null,
                    null,
                    CashMovementType.Income,
                    PaymentMethod.Card,
                    45m,
                    "Pagamento sintético",
                    new DateTimeOffset(2026, 10, 22, 12, 0, 0, TimeSpan.Zero),
                    "test"
                ),
            ]);

        var reconciliation = await new CashRegisterApplicationService(
            cash.Object,
            workspace.Object,
            Mock.Of<IReportsRepository>(),
            revoked,
            TimeProvider.System
        ).GetCashReconciliationAsync(establishment.Id, "2026-10-22", default);
        Assert.False(reconciliation.XdConnected);
        Assert.Equal(0m, reconciliation.XdTotal);
        Assert.Empty(reconciliation.XdTotalsByMethod);
        Assert.Empty(reconciliation.XdTotalsByEmployee!);
    }

    private sealed class FixedXdModules(Guid organizationId, bool licensed) : IOrganizationModules
    {
        public bool Licensed { get; set; } = licensed;

        public Task<bool> HasModuleAsync(Guid orgId, string module, CancellationToken ct)
        {
            return Task.FromResult(orgId == organizationId && module == ModuleCatalog.XdSync && Licensed);
        }
    }

    [PostgresFact]
    public async Task Upgrade_encrypts_legacy_once_and_preserves_verification_error_and_archive_metadata()
    {
        await using var database = Database();
        // One active uSendit account per company is enforced in the database, so each state gets its own company.
        var createdAt = new DateTimeOffset(2026, 10, 1, 10, 0, 0, TimeSpan.Zero);
        var verifiedAt = createdAt.AddDays(1);
        var plaintext = Configuration();
        var organizations = Enumerable.Range(0, 4).Select(_ => Organization()).ToArray();
        var configured = Connection(organizations[0].Id, plaintext, createdAt);
        var verified = Connection(organizations[1].Id, plaintext, createdAt);
        verified.MarkVerified(verifiedAt);
        var failed = Connection(organizations[2].Id, plaintext, createdAt);
        failed.MarkFailed("Ligação recusada", verifiedAt);
        var archived = Connection(organizations[3].Id, plaintext, createdAt);
        archived.MarkVerified(verifiedAt);
        archived.Archive();
        database.Organizations.AddRange(organizations);
        database.IntegrationConnections.AddRange(configured, verified, failed, archived);
        await database.SaveChangesAsync();
        var protection = Protection();
        var upgrade = new IntegrationSecretUpgradeService(database, protection);
        var ids = new[] { configured.Id, verified.Id, failed.Id, archived.Id };

        Assert.Equal(4, await upgrade.ProtectLegacyAsync(default));
        var ciphertext = await database
            .IntegrationConnections.AsNoTracking()
            .Where(x => ids.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id);
        Assert.Equal(0, await upgrade.ProtectLegacyAsync(default));
        foreach (var original in new[] { configured, verified, failed, archived })
        {
            var stored = ciphertext[original.Id];
            Assert.StartsWith(IntegrationSecretProtection.Prefix, stored.EncryptedConfiguration);
            Assert.DoesNotContain("sensitive-test-password", stored.EncryptedConfiguration);
            Assert.DoesNotContain("test-subuser", stored.EncryptedConfiguration);
            Assert.Equal(plaintext, protection.Read(original.OrganizationId, stored.EncryptedConfiguration));
            Assert.Equal(original.Status, stored.Status);
            Assert.Equal(original.CreatedAt, stored.CreatedAt);
            Assert.Equal(original.LastVerifiedAt, stored.LastVerifiedAt);
            Assert.Equal(original.LastError, stored.LastError);
            Assert.Equal(original.Name, stored.Name);
            Assert.Equal(original.Provider, stored.Provider);
        }

        var afterSecondRun = await database
            .IntegrationConnections.AsNoTracking()
            .Where(x => ids.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id);
        Assert.All(
            ciphertext.Values,
            row => Assert.Equal(row.EncryptedConfiguration, afterSecondRun[row.Id].EncryptedConfiguration)
        );
    }

    [PostgresFact]
    public async Task Stored_source_decrypts_only_with_correct_key_and_organization()
    {
        await using var database = Database();
        var organization = Organization();
        var foreignOrganization = Organization();
        var protection = Protection();
        var encrypted = protection.Protect(organization.Id, Configuration());
        database.Organizations.AddRange(organization, foreignOrganization);
        database.IntegrationConnections.AddRange(
            Connection(organization.Id, encrypted, DateTimeOffset.UtcNow),
            Connection(foreignOrganization.Id, encrypted, DateTimeOffset.UtcNow)
        );
        await database.SaveChangesAsync();

        var loaded = await new StoredSmsAccountSource(database, protection).LoadAsync(
            organization.Id,
            default
        );

        Assert.NotNull(loaded);
        Assert.Equal("test-subuser", loaded["USendit:Username"]);
        Assert.Equal("sensitive-test-password", loaded["USendit:Password"]);
        Assert.Equal("TESTE", loaded["USendit:Sender"]);
        Assert.Null(
            await new StoredSmsAccountSource(database, protection).LoadAsync(foreignOrganization.Id, default)
        );
        Assert.Null(
            await new StoredSmsAccountSource(database, Protection()).LoadAsync(organization.Id, default)
        );
        Assert.Null(await new StoredSmsAccountSource(database).LoadAsync(organization.Id, default));
    }

    [PostgresFact]
    public async Task Upgrade_leaves_invalid_legacy_and_unreadable_protected_rows_untouched()
    {
        await using var database = Database();
        var organization = Organization();
        var unreadableOrganization = Organization();
        var invalidLegacy = Connection(organization.Id, "{not-json", DateTimeOffset.UtcNow);
        var unreadable = Connection(
            unreadableOrganization.Id,
            IntegrationSecretProtection.Prefix + "corrupted-payload",
            DateTimeOffset.UtcNow
        );
        var otherProvider = new IntegrationConnection(
            Guid.NewGuid(),
            organization.Id,
            "XD unchanged",
            IntegrationProvider.Xd,
            "{}",
            DateTimeOffset.UtcNow
        );
        database.Organizations.AddRange(organization, unreadableOrganization);
        database.IntegrationConnections.AddRange(invalidLegacy, unreadable, otherProvider);
        await database.SaveChangesAsync();

        Assert.Equal(
            0,
            await new IntegrationSecretUpgradeService(database, Protection()).ProtectLegacyAsync(default)
        );

        var rows = await database
            .IntegrationConnections.AsNoTracking()
            .Where(x => x.OrganizationId == organization.Id || x.OrganizationId == unreadableOrganization.Id)
            .ToDictionaryAsync(x => x.Id);
        Assert.Equal(invalidLegacy.EncryptedConfiguration, rows[invalidLegacy.Id].EncryptedConfiguration);
        Assert.Equal(unreadable.EncryptedConfiguration, rows[unreadable.Id].EncryptedConfiguration);
        Assert.Equal(otherProvider.EncryptedConfiguration, rows[otherProvider.Id].EncryptedConfiguration);
    }

    [PostgresFact]
    public async Task Upgrade_never_overwrites_a_secret_saved_after_its_candidate_read()
    {
        await AssertConcurrentUpgrade(IntegrationProvider.USendit);
        await AssertConcurrentUpgrade(IntegrationProvider.Xd);
    }

    private async Task AssertConcurrentUpgrade(IntegrationProvider provider)
    {
        await using var seed = Database();
        var organization = Organization();

        string Config(string password)
        {
            return provider == IntegrationProvider.USendit
                ? Configuration(password)
                : IntegrationConfigSerializer.Serialize(
                    new XdConnectionConfig("xd.internal", 3308, "xd", "reader", password, 1)
                );
        }

        var row = new IntegrationConnection(
            Guid.NewGuid(),
            organization.Id,
            "Test",
            provider,
            Config("old-password"),
            DateTimeOffset.UtcNow
        );
        seed.Organizations.Add(organization);
        seed.IntegrationConnections.Add(row);
        await seed.SaveChangesAsync();
        var protection = Protection();
        var replacement = protection.Protect(organization.Id, Config("updated-password"), provider);
        var concurrentEdit = new BeforeUpgradeWrite(async () =>
        {
            await using var editor = Database();
            await editor
                .IntegrationConnections.Where(x => x.Id == row.Id)
                .ExecuteUpdateAsync(update => update.SetProperty(x => x.EncryptedConfiguration, replacement));
        });
        await using var upgrading = Database(concurrentEdit);

        Assert.Equal(
            0,
            await new IntegrationSecretUpgradeService(upgrading, protection).ProtectLegacyAsync(default)
        );

        Assert.True(concurrentEdit.Executed);
        var stored = await seed.IntegrationConnections.AsNoTracking().SingleAsync(x => x.Id == row.Id);
        Assert.Equal(replacement, stored.EncryptedConfiguration);
        Assert.Contains(
            "updated-password",
            protection.Read(organization.Id, stored.EncryptedConfiguration, provider)!
        );
    }

    private sealed class BeforeUpgradeWrite(Func<Task> edit) : DbCommandInterceptor
    {
        public bool Executed { get; private set; }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default
        )
        {
            if (!Executed && command.CommandText.StartsWith("UPDATE", StringComparison.Ordinal))
            {
                Executed = true;
                await edit();
            }

            return result;
        }
    }

    private static Organization Organization()
    {
        return new Organization(Guid.NewGuid(), "Secret upgrade test", null, null, DateTimeOffset.UtcNow);
    }

    private static string Configuration(string password = "sensitive-test-password")
    {
        return IntegrationConfigSerializer.SerializeUSendit(
            new USenditConnectionConfig("test-subuser", password, "TESTE", "Sandbox", 1, 4, 200, 1000)
        );
    }

    private static IntegrationConnection Connection(
        Guid organizationId,
        string configuration,
        DateTimeOffset now
    )
    {
        return new IntegrationConnection(
            Guid.NewGuid(),
            organizationId,
            "SMS account",
            IntegrationProvider.USendit,
            configuration,
            now
        );
    }
}
