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
        var database = "gabineteflow_test_admin_concurrency_" + Guid.NewGuid().ToString("N");
        var created = false;
        await using var server = new NpgsqlConnection(TestPostgres.ConnectionString);
        await server.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE DATABASE \"{database}\"", server))
        {
            await create.ExecuteNonQueryAsync();
            created = true;
        }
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
            var otherOrg = Guid.NewGuid();
            var clinic = Guid.NewGuid();
            var clinicFallback = Guid.NewGuid();
            var clinicArchived = Guid.NewGuid();
            var clinicCrossOrg = Guid.NewGuid();
            var subscription = Guid.NewGuid();
            var activeGrant = Guid.NewGuid();
            var olderSms = Guid.NewGuid();
            var currentSms = Guid.NewGuid();
            var assignedXd = Guid.NewGuid();
            var newerXd = Guid.NewGuid();
            var fallbackOlderXd = Guid.NewGuid();
            var fallbackNewerXd = Guid.NewGuid();
            var archivedNewerXd = Guid.NewGuid();
            var activeOlderXd = Guid.NewGuid();
            var otherOrgXd = Guid.NewGuid();
            var sameOrgXd = Guid.NewGuid();

            var assignmentDetails = $"EstablishmentId={clinic}";
            var archivedAuditDetails = $"EstablishmentId={clinicArchived}";
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO admin.organizations ("Id", "LegalName", "Status", "CreatedAt")
                VALUES ({org}, 'Migration test', 'Active', now()),
                       ({otherOrg}, 'Other org', 'Active', now());
                INSERT INTO admin.establishments ("Id", "OrganizationId", "Name", "TimeZone", "Active", "CreatedAt")
                VALUES ({clinic}, {org}, 'Test clinic', 'Europe/Lisbon', true, now()),
                       ({clinicFallback}, {org}, 'Fallback clinic', 'Europe/Lisbon', true, now()),
                       ({clinicArchived}, {org}, 'Archived link clinic', 'Europe/Lisbon', true, now()),
                       ({clinicCrossOrg}, {org}, 'Cross org clinic', 'Europe/Lisbon', true, now());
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
                       ({newerXd}, {org}, 'Newer XD', 'Xd', 'fixture', 'Configured', now()),
                       ({fallbackOlderXd}, {org}, 'Fallback Older XD', 'Xd', 'fixture', 'Configured', now() - interval '2 days'),
                       ({fallbackNewerXd}, {org}, 'Fallback Newer XD', 'Xd', 'fixture', 'Configured', now() - interval '1 hour'),
                       ({archivedNewerXd}, {org}, 'Archived Newer XD', 'Xd', 'fixture', 'Archived', now()),
                       ({activeOlderXd}, {org}, 'Active Older XD', 'Xd', 'fixture', 'Configured', now() - interval '2 days'),
                       ({otherOrgXd}, {otherOrg}, 'Other Org XD', 'Xd', 'fixture', 'Configured', now()),
                       ({sameOrgXd}, {org}, 'Same Org XD', 'Xd', 'fixture', 'Configured', now() - interval '2 days');
                INSERT INTO admin.establishment_integrations ("EstablishmentId", "IntegrationConnectionId")
                VALUES ({clinic}, {assignedXd}), ({clinic}, {newerXd}),
                       ({clinicFallback}, {fallbackOlderXd}), ({clinicFallback}, {fallbackNewerXd}),
                       ({clinicArchived}, {archivedNewerXd}), ({clinicArchived}, {activeOlderXd}),
                       ({clinicCrossOrg}, {otherOrgXd}), ({clinicCrossOrg}, {sameOrgXd});
                INSERT INTO admin.commercial_audit_entries ("Id", "ActorId", "Action", "TargetType", "TargetId", "Details", "CreatedAt")
                VALUES (gen_random_uuid(), 'test', 'Integration.Assigned', 'IntegrationConnection',
                        {assignedXd}, {assignmentDetails}, now()),
                       (gen_random_uuid(), 'test', 'Integration.Assigned', 'IntegrationConnection',
                        {archivedNewerXd}, {archivedAuditDetails}, now());
                """
            );

            // Guard refuses migration startup when public."Clinics"."Version" does not exist yet.
            var guardError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                AdminSchemaGuard.EnsureOperationalSchemaReadyAsync(db)
            );
            Assert.Contains("Clinics.Version", guardError.Message);

            await db.Database.ExecuteSqlRawAsync(
                """
                CREATE TABLE public."Clinics" ("Id" uuid PRIMARY KEY, "Version" integer NOT NULL DEFAULT 1);
                """
            );
            await AdminSchemaGuard.EnsureOperationalSchemaReadyAsync(db);

            await db.Database.MigrateAsync();

            var grant = await db.SubscriptionModules.SingleAsync(x => x.SubscriptionId == subscription);
            Assert.Equal(activeGrant, grant.Id);
            Assert.True(grant.Active);
            Assert.Equal("Archived", (await db.IntegrationConnections.FindAsync(olderSms))!.Status);
            Assert.Equal("Configured", (await db.IntegrationConnections.FindAsync(currentSms))!.Status);
            var links = await db.EstablishmentIntegrations.ToDictionaryAsync(
                x => x.EstablishmentId,
                x => x.IntegrationConnectionId
            );
            Assert.Equal(assignedXd, links[clinic]);
            Assert.Equal(fallbackNewerXd, links[clinicFallback]);
            Assert.Equal(activeOlderXd, links[clinicArchived]);
            Assert.Equal(sameOrgXd, links[clinicCrossOrg]);
            Assert.True(await db.IntegrationConnections.AnyAsync(x => x.Id == newerXd));
            Assert.False(db.Database.HasPendingModelChanges());

            // Verify Down() reverts schema cleanly and re-Up() restores all guards without model drift.
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync(previous);
            var versionColExistsAfterDown = await db
                .Database.SqlQueryRaw<bool>(
                    """
                    SELECT EXISTS (
                        SELECT 1 FROM information_schema.columns
                        WHERE table_schema = 'admin' AND table_name = 'organizations' AND column_name = 'Version'
                    ) AS "Value"
                    """
                )
                .SingleAsync();
            Assert.False(versionColExistsAfterDown);

            await db.Database.MigrateAsync();
            Assert.False(db.Database.HasPendingModelChanges());
            var finalLinks = await db.EstablishmentIntegrations.ToDictionaryAsync(
                x => x.EstablishmentId,
                x => x.IntegrationConnectionId
            );
            Assert.Equal(assignedXd, finalLinks[clinic]);
            Assert.Equal(fallbackNewerXd, finalLinks[clinicFallback]);
            Assert.Equal(activeOlderXd, finalLinks[clinicArchived]);
            Assert.Equal(sameOrgXd, finalLinks[clinicCrossOrg]);
        }
        finally
        {
            if (created && database.StartsWith("gabineteflow_test_", StringComparison.Ordinal))
            {
                await using var drop = new NpgsqlCommand(
                    $"DROP DATABASE \"{database}\" WITH (FORCE)",
                    server
                );
                await drop.ExecuteNonQueryAsync();
            }
        }
    }
}
