using System.Data.Common;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Exceptions;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Integrations;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed partial class StoredSmsAdminConfigurationTests
{
    [PostgresTheory]
    [InlineData("before-lock")]
    [InlineData("provider-result")]
    public async Task Reconciliation_uses_original_account_or_skips_closed_claim(string pausePoint)
    {
        var protection = new IntegrationSecretProtection(new EphemeralDataProtectionProvider());
        var (organization, message, integration) = await SeedUnknownAsync(protection);
        var pause = new ReconciliationPause(pausePoint);
        using var configuration = new SmsAccountConfiguration(new ConfigurationBuilder().Build(), true);
        var gateway = new PausedGateway(pause, configuration);
        await using var ledger = NpgsqlDataSource.Create(fixture.Connection);
        var credits = new SmsCreditService(ledger, TimeProvider.System);
        await credits.AdjustAsync("operator", organization, 10, "Synthetic", Guid.NewGuid(), default);
        Assert.True(await credits.TryReserveAsync(organization, message.Id, 3, default));
        var services = new ServiceCollection();
        services.AddDbContext<ApplicationDbContext>(o =>
            o.UseNpgsql(fixture.Connection).AddInterceptors(pause)
        );
        services.AddScoped<ICommunicationsDatabase, ReconciliationDatabase>();
        services.AddSingleton<ISmsAccountSource>(new TestAccountSource(this, protection));
        services.AddSingleton<ISmsGateway>(gateway);
        services.AddSingleton<ISmsCredits>(credits);
        await using var provider = services.BuildServiceProvider();
        using var worker = new OutboxProcessor(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new ReconciliationGate(),
            TimeProvider.System,
            configuration,
            NullLogger<OutboxProcessor>.Instance
        );
        var reconciliation = worker.ReconcileAsync(default);
        await pause.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var closing = CloseAndReplaceAsync(organization, message.Id, integration, protection);
        try
        {
            if (pausePoint == "before-lock")
            {
                await closing.WaitAsync(TimeSpan.FromSeconds(10));
            }
            else
            {
                await Task.Delay(150);
                Assert.False(closing.IsCompleted);
            }
        }
        finally
        {
            pause.Release.TrySetResult();
        }

        await reconciliation.WaitAsync(TimeSpan.FromSeconds(10));
        await closing.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(pausePoint == "before-lock" ? null : "account-a", gateway.Account);
        await using var verify = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(fixture.Connection).Options
        );
        var stored = await verify.Set<OutboxMessage>().AsNoTracking().SingleAsync(x => x.Id == message.Id);
        Assert.Equal(OutboxMessageStatus.Unknown, stored.Status);
        Assert.NotNull(stored.OperatorClosedAt);
        var claimAt = stored.NextAttemptAt;
        stored.MarkRejected("Late provider result", DateTimeOffset.UtcNow);
        Assert.Equal(
            0,
            await OutboxProcessor.PersistAsync(verify, stored, OutboxMessageStatus.Unknown, default, claimAt)
        );
        Assert.Equal(7, await credits.BalanceAsync(organization, default));
        var entries = await credits.LedgerAsync(organization, 100, default);
        Assert.DoesNotContain(
            entries,
            entry => entry.Kind == SmsLedgerKind.Settle || entry.Kind == SmsLedgerKind.Refund
        );
        await using var admin = Database();
        var account = await new StoredSmsAccountSource(admin, protection).LoadAsync(organization, default);
        Assert.Equal("account-b", account!["USendit:Username"]);
    }

    [PostgresFact]
    public async Task Changed_confirmation_set_is_rejected_and_all_closed_ids_are_audited()
    {
        var protection = new IntegrationSecretProtection(new EphemeralDataProtectionProvider());
        var (organization, message, _) = await SeedUnknownAsync(protection);
        var stale = SmsOperatorDisposition.Confirmation(organization, [message.Id]);
        await using var db = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(fixture.Connection).Options
        );
        var ids = new List<Guid> { message.Id };
        for (var i = 0; i < 24; i++)
        {
            var extra = OutboxMessage.Create(
                message.ClinicId,
                organization,
                "sms",
                "+351900000000",
                null,
                null,
                "Synthetic",
                $"extra-{i}"
            );
            extra.MarkUnknown("Synthetic timeout");
            db.Add(extra);
            ids.Add(extra.Id);
        }

        await db.SaveChangesAsync();
        await using var admin = Database();
        var repository = new AdminRepository(admin);
        var service = new IntegrationAdminService(
            repository,
            repository,
            repository,
            repository,
            repository,
            TimeProvider.System,
            secretProtection: protection
        );
        await Assert.ThrowsAsync<AdminConflictException>(() =>
            service.CloseUnknownSmsWithoutResendAsync("operator", organization, stale, default)
        );
        Assert.False(
            await db.Set<OutboxMessage>()
                .AnyAsync(x => x.OrganizationId == organization && x.OperatorClosedAt != null)
        );
        var current = SmsOperatorDisposition.Confirmation(organization, ids);
        Assert.Equal(
            25,
            await service.CloseUnknownSmsWithoutResendAsync("operator", organization, current, default)
        );
        await Assert.ThrowsAsync<AdminConflictException>(() =>
            service.CloseUnknownSmsWithoutResendAsync("operator", organization, current, default)
        );
        var health = await new CommunicationsService(
            new ReconciliationDatabase(db),
            new ReconciliationGate()
        ).GetHealthAsync(message.ClinicId, default);
        Assert.DoesNotContain(health.Warnings, warning => warning.Contains("aguardam confirma"));
        var audits = await admin
            .CommercialAuditEntries.Where(x => x.Action == "Integration.SmsClosedWithoutResend")
            .ToListAsync();
        Assert.Equal(2, audits.Count);
        foreach (var id in ids)
        {
            Assert.Single(audits, x => x.Details!.Contains(id.ToString()));
        }
    }

    [PostgresFact]
    public async Task Downgrade_refuses_to_remove_operator_dispositions()
    {
        var protection = new IntegrationSecretProtection(new EphemeralDataProtectionProvider());
        var (organization, message, _) = await SeedUnknownAsync(protection);
        await using var admin = Database();
        var repository = new AdminRepository(admin);
        var service = new IntegrationAdminService(
            repository,
            repository,
            repository,
            repository,
            repository,
            TimeProvider.System,
            secretProtection: protection
        );
        await service.CloseUnknownSmsWithoutResendAsync(
            "operator",
            organization,
            SmsOperatorDisposition.Confirmation(organization, [message.Id]),
            default
        );
        await using var db = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(fixture.Connection).Options
        );
        var before = db
            .Database.GetMigrations()
            .TakeWhile(x => !x.EndsWith("_SmsOperatorDisposition"))
            .Last();
        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            db.GetService<IMigrator>().MigrateAsync(before)
        );
        Assert.Contains("Cannot downgrade", error.MessageText);
        Assert.NotNull((await db.Set<OutboxMessage>().SingleAsync(x => x.Id == message.Id)).OperatorClosedAt);
    }

    private async Task<(Guid Organization, OutboxMessage Message, Guid Integration)> SeedUnknownAsync(
        IntegrationSecretProtection protection
    )
    {
        await using var admin = Database();
        var organization = await SeedOrganizationAsync(admin, "Synthetic reconciliation");
        var repository = new AdminRepository(admin);
        var service = new IntegrationAdminService(
            repository,
            repository,
            repository,
            repository,
            repository,
            TimeProvider.System,
            secretProtection: protection
        );
        var integration = await service.ConfigureUSenditIntegrationAsync(
            "operator",
            organization,
            null,
            Request,
            default
        );
        await using var db = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(fixture.Connection).Options
        );
        var clinic = new Clinic(Guid.NewGuid(), "Synthetic");
        db.Clinics.Add(clinic);
        db.ClinicOrganizations.Add(new ClinicOrganization(clinic.Id, organization));
        var message = OutboxMessage.Create(
            clinic.Id,
            organization,
            "sms",
            "+351900000000",
            null,
            null,
            "Synthetic",
            "unknown",
            createdAt: DateTimeOffset.UtcNow.AddMinutes(-20)
        );
        message.MarkUnknown("Synthetic timeout");
        db.Add(message);
        await db.SaveChangesAsync();
        return (organization, message, integration.Id);
    }

    private async Task CloseAndReplaceAsync(
        Guid organization,
        Guid messageId,
        Guid integration,
        IntegrationSecretProtection protection
    )
    {
        await using var admin = Database();
        var repository = new AdminRepository(admin);
        var service = new IntegrationAdminService(
            repository,
            repository,
            repository,
            repository,
            repository,
            TimeProvider.System,
            secretProtection: protection
        );
        await service.CloseUnknownSmsWithoutResendAsync(
            "operator",
            organization,
            SmsOperatorDisposition.Confirmation(organization, [messageId]),
            default
        );
        await service.ConfigureUSenditIntegrationAsync(
            "operator",
            organization,
            integration,
            Request with
            {
                Username = "account-b",
            },
            default
        );
    }

    private sealed class ReconciliationDatabase(ApplicationDbContext db) : ICommunicationsDatabase
    {
        public DbContext Context => db;
    }

    private sealed class ReconciliationGate : IDeliveryGate
    {
        public bool SendingEnabled => true;
    }

    private sealed class TestAccountSource(
        StoredSmsAdminConfigurationTests owner,
        IntegrationSecretProtection protection
    ) : ISmsAccountSource
    {
        public async Task<IReadOnlyDictionary<string, string?>?> LoadAsync(
            Guid organizationId,
            CancellationToken ct
        )
        {
            await using var db = owner.Database();
            return await new StoredSmsAccountSource(db, protection).LoadAsync(organizationId, ct);
        }
    }

    private sealed class ReconciliationPause(string point) : DbCommandInterceptor
    {
        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task BeforeResultAsync(CancellationToken ct)
        {
            if (point != "provider-result")
            {
                return;
            }

            Entered.TrySetResult();
            await Release.Task.WaitAsync(ct);
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default
        )
        {
            if (point == "before-lock" && command.CommandText.Contains("pg_advisory_xact_lock"))
            {
                Entered.TrySetResult();
                await Release.Task.WaitAsync(cancellationToken);
            }

            return result;
        }
    }

    private sealed class PausedGateway(ReconciliationPause pause, SmsAccountConfiguration configuration)
        : ISmsGateway
    {
        public string? Account { get; private set; }

        public Task<GatewayResult> SendAsync(SmsSubmission message, CancellationToken ct)
        {
            throw new InvalidOperationException("Must not resend");
        }

        public async Task<GatewayResult> ReconcileAsync(Guid messageId, CancellationToken ct)
        {
            Account = configuration["USendit:Username"];
            await pause.BeforeResultAsync(ct);
            return new GatewayResult(DeliveryOutcome.Unknown);
        }
    }
}
