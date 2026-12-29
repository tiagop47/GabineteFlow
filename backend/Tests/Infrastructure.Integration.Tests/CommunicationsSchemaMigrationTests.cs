using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace GabineteFlow.Infrastructure.Integration.Tests;

// Moving the communications module to its own schema keeps every row: patient authorizations, SMS credits,
// their ledger and the recipient reservations, whichever host migrates first.
public sealed class CommunicationsSchemaMigrationTests
{
    [PostgresFact]
    public Task Clinic_migrating_first_moves_the_admin_ledgers_with_their_rows()
    {
        return MovesWithoutLoss(true);
    }

    [PostgresFact]
    public Task Admin_migrating_first_keeps_its_ledgers_until_the_clinic_moves_them()
    {
        return MovesWithoutLoss(false);
    }

    private static async Task MovesWithoutLoss(bool clinicFirst)
    {
        var server = TestPostgres.ConnectionString!;
        var database = "gabineteflow_test_comms_mig_" + Guid.NewGuid().ToString("N");
        await using var connection = new NpgsqlConnection(server);
        await connection.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE DATABASE \"{database}\"", connection))
        {
            await create.ExecuteNonQueryAsync();
        }

        try
        {
            var target = new NpgsqlConnectionStringBuilder(server)
            {
                Database = database,
                Pooling = false,
            }.ConnectionString;
            await using var clinic = new ApplicationDbContext(
                new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(target).Options
            );
            await using var admin = new AdminDbContext(
                new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(target).Options
            );
            await clinic.GetService<IMigrator>().MigrateAsync(Before(clinic, "_CommunicationsSchema"));
            await admin.GetService<IMigrator>().MigrateAsync(Before(admin, "_CommunicationsLeaveAdmin"));

            var (org, consenting, silent, message) = (
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid()
            );
            // Raw SQL: the current Organization model has columns the pre-migration admin schema lacks.
            await admin.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO admin.organizations ("Id", "LegalName", "Status", "CreatedAt")
                VALUES ({org}, 'Migração', 'Active', now());
                """
            );
            await clinic.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "Patients" ("Id", "OrganizationId", "Name", "Active", "CreatedAt", "Version",
                  "TransactionalSmsAllowed", "PromotionalEmailConsent", "CommunicationPreferencesUpdatedAt",
                  "CommunicationPreferencesUpdatedBy")
                VALUES ({consenting}, {org}, 'Autorizou', true, now(), 3, true, true, now(), 'reception-1'),
                       ({silent}, {org}, 'Nada autorizado', true, now(), 1, false, false, NULL, NULL);
                INSERT INTO admin.sms_wallets ("OrganizationId", "Balance", "UpdatedAt") VALUES ({org}, 24, now());
                INSERT INTO admin.sms_ledger ("Id", "OrganizationId", "Amount", "Kind", "Reason", "MessageId",
                  "ActorId", "BalanceAfter", "At")
                VALUES (gen_random_uuid(), {org}, 25, 'Credit', 'Compra', NULL, 'owner', 25, now()),
                       (gen_random_uuid(), {org}, -1, 'Reserve', 'Envio', {message}, 'system', 24, now());
                INSERT INTO admin.communication_reservations ("Id", "OrganizationId", "Channel", "RecipientKey",
                  "ClientKey", "EventKey", "ReservedAt", "BlockedUntil")
                VALUES (gen_random_uuid(), {org}, 'sms', 'recipient-hash', NULL, 'event-hash', now(),
                        now() + interval '60 seconds');
                """
            );

            if (clinicFirst)
            {
                await clinic.Database.MigrateAsync();
                await admin.Database.MigrateAsync();
            }
            else
            {
                await admin.Database.MigrateAsync();
                await clinic.Database.MigrateAsync();
            }

            Assert.Equal(
                24,
                await Scalar<int>(
                    clinic,
                    $"SELECT \"Balance\" AS \"Value\" FROM communications.sms_wallets WHERE \"OrganizationId\" = '{org}'"
                )
            );
            Assert.Equal(
                2,
                await Scalar<int>(clinic, "SELECT count(*)::int AS \"Value\" FROM communications.sms_ledger")
            );
            Assert.Equal(
                1,
                await Scalar<int>(
                    clinic,
                    "SELECT count(*)::int AS \"Value\" FROM communications.communication_reservations"
                )
            );
            Assert.Equal(
                0,
                await Scalar<int>(
                    clinic,
                    """
                    SELECT count(*)::int AS "Value" FROM (VALUES (to_regclass('admin.sms_wallets')),
                      (to_regclass('admin.sms_ledger')), (to_regclass('admin.communication_reservations'))) t(r)
                    WHERE r IS NOT NULL
                    """
                )
            );
            // Only what was authorized moves; the patient without choices keeps "nothing authorized" (no row).
            Assert.Equal(
                "True|False|False|True|reception-1|1",
                await Scalar<string>(
                    clinic,
                    $"""
                    SELECT concat_ws('|', initcap("TransactionalSmsAllowed"::text), initcap("TransactionalEmailAllowed"::text),
                      initcap("PromotionalSmsConsent"::text), initcap("PromotionalEmailConsent"::text), "UpdatedBy", "Version")
                      AS "Value"
                    FROM communications.recipient_preferences WHERE "PatientId" = '{consenting}'
                    """
                )
            );
            Assert.Equal(
                1,
                await Scalar<int>(
                    clinic,
                    "SELECT count(*)::int AS \"Value\" FROM communications.recipient_preferences"
                )
            );
            Assert.Equal(
                0,
                await Scalar<int>(
                    clinic,
                    """
                    SELECT count(*)::int AS "Value" FROM information_schema.columns
                    WHERE table_name = 'Patients' AND column_name IN ('TransactionalSmsAllowed', 'PromotionalEmailConsent')
                    """
                )
            );
            // The credits ledger is evidence: the database itself refuses to rewrite it.
            await Assert.ThrowsAsync<PostgresException>(() =>
                clinic.Database.ExecuteSqlRawAsync("UPDATE communications.sms_ledger SET \"Amount\" = 1000")
            );
            Assert.False(clinic.Database.HasPendingModelChanges());
            Assert.False(admin.Database.HasPendingModelChanges());
        }
        finally
        {
            if (!database.StartsWith("gabineteflow_test_comms_mig_", StringComparison.Ordinal))
            {
                throw new InvalidOperationException();
            }

            await using var drop = new NpgsqlCommand(
                $"DROP DATABASE \"{database}\" WITH (FORCE)",
                connection
            );
            await drop.ExecuteNonQueryAsync();
        }
    }

    private static string Before(DbContext db, string migration)
    {
        return db
            .Database.GetMigrations()
            .TakeWhile(x => !x.EndsWith(migration, StringComparison.Ordinal))
            .Last();
    }

    private static Task<T> Scalar<T>(DbContext db, string sql)
    {
        return db.Database.SqlQueryRaw<T>(sql).SingleAsync();
    }
}
