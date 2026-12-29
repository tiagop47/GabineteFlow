using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Exceptions;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Integrations;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed partial class StoredSmsAdminConfigurationTests : IAsyncLifetime
{
    // One database per test: the Admin refuses an installation with more than one company, and each test seeds one.
    private readonly PostgresFixture fixture = new();

    public Task InitializeAsync()
    {
        return fixture.InitializeAsync();
    }

    public Task DisposeAsync()
    {
        return fixture.DisposeAsync();
    }

    private AdminDbContext Database()
    {
        return new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
        );
    }

    private static readonly ConfigureUSenditIntegrationRequest Request = new(
        "SMS",
        "account-a",
        "test-password",
        "TEST",
        "Sandbox",
        1,
        4,
        10,
        100
    );

    [PostgresTheory]
    [InlineData(true, "username")]
    [InlineData(false, "mode")]
    [InlineData(false, "archive")]
    public async Task Unresolved_sms_prevents_account_replacement_but_allows_password_rotation(
        bool processing,
        string change
    )
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await using var admin = Database();
        var organizationId = await SeedOrganizationAsync(admin, "SMS de teste");
        var clinic = new Clinic(Guid.NewGuid(), "SMS de teste");
        db.Clinics.Add(clinic);
        db.ClinicOrganizations.Add(new ClinicOrganization(clinic.Id, organizationId));
        await db.SaveChangesAsync();

        var protection = new IntegrationSecretProtection(new EphemeralDataProtectionProvider());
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

        Task<IntegrationConnectionView> ConfigureAsync(
            Guid? integrationId,
            ConfigureUSenditIntegrationRequest request
        )
        {
            return service.ConfigureUSenditIntegrationAsync(
                "test",
                organizationId,
                integrationId,
                request,
                default
            );
        }

        var original = await ConfigureAsync(null, Request);
        var message = OutboxMessage.Create(
            clinic.Id,
            organizationId,
            "sms",
            "+351900000000",
            null,
            null,
            "Fixture only",
            original.Id.ToString()
        );
        if (processing)
        {
            message.MarkProcessing();
        }
        else
        {
            message.MarkUnknown("Fixture timeout");
        }

        db.Set<OutboxMessage>().Add(message);
        await db.SaveChangesAsync();

        var failure = await Assert.ThrowsAsync<AdminConflictException>(() =>
            change switch
            {
                "username" => ConfigureAsync(original.Id, Request with { Username = "account-b" }),
                "mode" => ConfigureAsync(original.Id, Request with { Mode = "Live" }),
                _ => service.DeleteIntegrationAsync("test", original.Id, default),
            }
        );
        Assert.Contains("reconcilie os envios na conta original", failure.Message);
        await ConfigureAsync(original.Id, Request with { Password = "rotated-test-password" });

        await using var stored = Database();
        var account = await new StoredSmsAccountSource(stored, protection).LoadAsync(organizationId, default);
        Assert.NotNull(account);
        Assert.Equal("account-a", account["USendit:Username"]);
        Assert.Equal("Sandbox", account["Communications:Delivery:Mode"]);
        Assert.Equal("rotated-test-password", account["USendit:Password"]);
    }

    [PostgresFact]
    public async Task Closing_unknown_sms_without_resend_allows_replacement_and_keeps_the_outcome_unknown()
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await using var admin = Database();
        var organizationId = await SeedOrganizationAsync(admin, "SMS de teste");
        var clinic = new Clinic(Guid.NewGuid(), "SMS de teste");
        db.Clinics.Add(clinic);
        db.ClinicOrganizations.Add(new ClinicOrganization(clinic.Id, organizationId));
        await db.SaveChangesAsync();
        var protection = new IntegrationSecretProtection(new EphemeralDataProtectionProvider());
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
        var original = await service.ConfigureUSenditIntegrationAsync(
            "test",
            organizationId,
            null,
            Request,
            default
        );
        var unknown = OutboxMessage.Create(
            clinic.Id,
            organizationId,
            "sms",
            "+351900000000",
            null,
            null,
            "Fixture only",
            "unknown-1"
        );
        unknown.MarkUnknown("Fixture timeout");
        var inFlight = OutboxMessage.Create(
            clinic.Id,
            organizationId,
            "sms",
            "+351900000001",
            null,
            null,
            "Fixture only",
            "processing-1"
        );
        inFlight.MarkProcessing();
        db.Set<OutboxMessage>().AddRange(unknown, inFlight);
        await db.SaveChangesAsync();

        Task<IntegrationConnectionView> Replace()
        {
            return service.ConfigureUSenditIntegrationAsync(
                "test",
                organizationId,
                original.Id,
                Request with
                {
                    Username = "account-b",
                },
                default
            );
        }

        await Assert.ThrowsAsync<AdminConflictException>(Replace);
        var confirmation = SmsOperatorDisposition.Confirmation(organizationId, [unknown.Id]);
        var first = await service.CloseUnknownSmsWithoutResendAsync(
            "operator",
            organizationId,
            confirmation,
            default
        );
        await Assert.ThrowsAsync<AdminConflictException>(() =>
            service.CloseUnknownSmsWithoutResendAsync("operator", organizationId, confirmation, default)
        );

        Assert.Equal(1, first);

        // A message still being processed keeps blocking the replacement.
        await Assert.ThrowsAsync<AdminConflictException>(Replace);
        await db.Set<OutboxMessage>().Where(x => x.Id == inFlight.Id).ExecuteDeleteAsync();
        await Replace();

        await using var verify = fixture.Factory.Services.CreateAsyncScope();
        var stored = await verify
            .ServiceProvider.GetRequiredService<ApplicationDbContext>()
            .Set<OutboxMessage>()
            .AsNoTracking()
            .SingleAsync(x => x.Id == unknown.Id);
        Assert.Equal(OutboxMessageStatus.Unknown, stored.Status);
        Assert.NotNull(stored.OperatorClosedAt);
        Assert.Equal("Fixture timeout", stored.LastError);
        Assert.Null(stored.ExternalMessageId);
        await using var auditDb = Database();
        var audits = await auditDb
            .CommercialAuditEntries.Where(x => x.Action == "Integration.SmsClosedWithoutResend")
            .ToListAsync();
        var audit = Assert.Single(audits);
        Assert.Equal("operator", audit.ActorId);
        Assert.Contains(unknown.Id.ToString(), audit.Details);
    }

    [PostgresFact]
    public async Task Admin_configuration_round_trip_loads_canonical_endpoints_and_integer_credit_boundaries()
    {
        var protection = new IntegrationSecretProtection(new EphemeralDataProtectionProvider());
        await using var setup = Database();
        var organizationId = await SeedOrganizationAsync(setup, "Synthetic round trip");
        Guid? integrationId = null;
        foreach (var mode in new[] { "Sandbox", "Live" })
        {
            var host = mode == "Live" ? "api.usendit.pt" : "apitest.usendit.pt";
            var endpoint = $"https://{host}/v2/remoteusendit.asmx";
            await using (var database = Database())
            {
                var repository = new AdminRepository(database);
                var service = new IntegrationAdminService(
                    repository,
                    repository,
                    repository,
                    repository,
                    repository,
                    TimeProvider.System,
                    secretProtection: protection
                );
                var configured = await service.ConfigureUSenditIntegrationAsync(
                    "synthetic-actor",
                    organizationId,
                    integrationId,
                    new ConfigureUSenditIntegrationRequest(
                        "SMS",
                        "test-user",
                        "test-password",
                        "TEST",
                        mode,
                        1,
                        1000,
                        1,
                        int.MaxValue
                    ),
                    default
                );
                integrationId = configured.Id;
            }

            await using var reloaded = Database();
            var account = await new StoredSmsAccountSource(reloaded, protection).LoadAsync(
                organizationId,
                default
            );
            Assert.NotNull(account);
            Assert.Equal(
                $"{integrationId:N}:{(mode == "Sandbox" ? 1 : 2)}",
                account[ISmsAccountSource.AccountRevisionKey]
            );
            Assert.Equal(endpoint, account["USendit:Endpoint"]);
            Assert.Equal(mode, account["Communications:Delivery:Mode"]);
            Assert.Equal("1", account["USendit:CreditsPerSegmentPortugal"]);
            Assert.Equal("1000", account["USendit:CreditsPerSegmentInternational"]);
            Assert.Equal("1", account["Communications:Limits:SmsCreditsPerOrganizationPerDay"]);
            Assert.Equal("2147483647", account["Communications:Limits:SmsCreditsPlatformPerDay"]);
        }
    }

    private static async Task<Guid> SeedOrganizationAsync(AdminDbContext db, string name)
    {
        var organizationId = Guid.NewGuid();
        db.Organizations.Add(new Organization(organizationId, name, null, null, DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();
        return organizationId;
    }
}
