using GabineteFlow.Admin.Core.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed class AdminConcurrencyMigrationTests
{
    [PostgresFact]
    public async Task Upgrade_preserves_effective_grants_current_sms_account_and_latest_xd_assignment()
    {
        var database = "gf_admin_concurrency_" + Guid.NewGuid().ToString("N");
        await using var server = new NpgsqlConnection(TestPostgres.ConnectionString);
        await server.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE DATABASE \"{database}\"", server))
            await create.ExecuteNonQueryAsync();
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(TestPostgres.ConnectionString)
            {
                Database = database,
                Pooling = false,
            }.ConnectionString;
            await using var db = new AdminDbContext(
                new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(connection).Options
            );
            var previous = db
                .Database.GetMigrations()
                .TakeWhile(x => !x.EndsWith("_AdminConcurrencyGuards"))
                .Last();
            await db.GetService<IMigrator>().MigrateAsync(previous);

            var org = Guid.NewGuid();
            var clinic = Guid.NewGuid();
            var subscription = Guid.NewGuid();
            var activeGrant = Guid.NewGuid();
            var olderSms = Guid.NewGuid();
            var currentSms = Guid.NewGuid();
            var assignedXd = Guid.NewGuid();
            var newerXd = Guid.NewGuid();

            var assignmentDetails = $"EstablishmentId={clinic}";
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO admin.organizations ("Id", "LegalName", "Status", "CreatedAt")
                VALUES ({org}, 'Migration test', 'Active', now());
                INSERT INTO admin.establishments ("Id", "OrganizationId", "Name", "TimeZone", "Active", "CreatedAt")
                VALUES ({clinic}, {org}, 'Test clinic', 'Europe/Lisbon', true, now());
                INSERT INTO admin.subscriptions
                    ("Id", "OrganizationId", "Status", "StartsAt", "CurrentPeriodEnd", "MaxActiveUsers", "GracePeriodDays")
                VALUES ({subscription}, {org}, 'Active', now(), now(), 3, 5);
                INSERT INTO admin.subscription_modules ("Id", "SubscriptionId", "ModuleCode", "Scope", "Active", "EnabledAt")
                VALUES (gen_random_uuid(), {subscription}, 'Communications', 'Organization', false, now() - interval '3 days'),
                       ({activeGrant}, {subscription}, 'Communications', 'Organization', true, now() - interval '2 days'),
                       (gen_random_uuid(), {subscription}, 'Communications', 'Organization', true, now());
                INSERT INTO admin.integration_connections
                    ("Id", "OrganizationId", "Name", "Provider", "EncryptedConfiguration", "Status", "CreatedAt")
                VALUES ({olderSms}, {org}, 'Old SMS', 'USendit', 'fixture', 'Verified', now() - interval '1 day'),
                       ({currentSms}, {org}, 'Current SMS', 'USendit', 'fixture', 'Configured', now()),
                       ({assignedXd}, {org}, 'Assigned XD', 'Xd', 'fixture', 'Configured', now() - interval '1 day'),
                       ({newerXd}, {org}, 'Newer XD', 'Xd', 'fixture', 'Configured', now());
                INSERT INTO admin.establishment_integrations ("EstablishmentId", "IntegrationConnectionId")
                VALUES ({clinic}, {assignedXd}), ({clinic}, {newerXd});
                INSERT INTO admin.commercial_audit_entries ("Id", "ActorId", "Action", "TargetType", "TargetId", "Details", "CreatedAt")
                VALUES (gen_random_uuid(), 'test', 'Integration.Assigned', 'IntegrationConnection',
                        {assignedXd}, {assignmentDetails}, now());
                """
            );

            await db.Database.MigrateAsync();

            var grant = await db.SubscriptionModules.SingleAsync(x => x.SubscriptionId == subscription);
            Assert.Equal(activeGrant, grant.Id);
            Assert.True(grant.Active);
            Assert.Equal("Archived", (await db.IntegrationConnections.FindAsync(olderSms))!.Status);
            Assert.Equal("Configured", (await db.IntegrationConnections.FindAsync(currentSms))!.Status);
            Assert.Equal(
                assignedXd,
                (await db.EstablishmentIntegrations.SingleAsync()).IntegrationConnectionId
            );
            Assert.True(await db.IntegrationConnections.AnyAsync(x => x.Id == newerXd));
            Assert.False(db.Database.HasPendingModelChanges());
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP DATABASE \"{database}\" WITH (FORCE)", server);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
