using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Admin.Tests.Services;

// A real PostgreSQL round-trip: a row written before the Mailgun → Resend migration keeps the
// historical "Mailgun" provider string in the database and must materialize and render as legacy
// beside a live "Resend" row of the same organization.
public sealed class LegacyMailgunPostgresTests
{
    // The runtime refuses plaintext Resend JSON: the stored row is seeded with the same
    // gf:resend:v1: envelope the Admin write path produces.
    private static readonly IntegrationSecretProtection Protection = new(
        new EphemeralDataProtectionProvider()
    );

    [AdminPostgresFact]
    public async Task Stored_mailgun_row_materializes_as_legacy_beside_resend_row()
    {
        var server = TestPostgres.ConnectionString!;
        var database = "gabineteflow_test_admin_legacy_" + Guid.NewGuid().ToString("N");
        var connection = new NpgsqlConnectionStringBuilder(server)
        {
            Database = database,
            Pooling = false,
        }.ConnectionString;
        var created = false;
        try
        {
            await using (var root = new NpgsqlConnection(server))
            {
                await root.OpenAsync();
                await using var command = new NpgsqlCommand($"CREATE DATABASE \"{database}\"", root);
                await command.ExecuteNonQueryAsync();
                created = true;
            }

            var organizationId = Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;
            await using (
                var db = new AdminDbContext(
                    new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(connection).Options
                )
            )
            {
                await db.Database.MigrateAsync();
                db.Add(new Organization(organizationId, "Org Legada", null, null, now));
                db.AddRange(
                    // The historical row: provider stored as the plain string "Mailgun".
                    new IntegrationConnection(
                        Guid.NewGuid(),
                        organizationId,
                        "Email antigo",
                        IntegrationProvider.Mailgun,
                        "encrypted-legacy-payload",
                        now
                    ),
                    new IntegrationConnection(
                        Guid.NewGuid(),
                        organizationId,
                        "Email novo",
                        IntegrationProvider.Resend,
                        Protection.Protect(
                            organizationId,
                            IntegrationConfigSerializer.SerializeResend(
                                new ResendConnectionConfig("re_teste", "no-reply@exemplo.pt", "Receção")
                            ),
                            IntegrationProvider.Resend
                        ),
                        now
                    )
                );
                await db.SaveChangesAsync();
            }

            // The historical value really is the bare string "Mailgun" in PostgreSQL.
            await using (var raw = new NpgsqlConnection(connection))
            {
                await raw.OpenAsync();
                await using var command = new NpgsqlCommand(
                    "SELECT \"Provider\" FROM admin.integration_connections WHERE \"Name\" = 'Email antigo'",
                    raw
                );
                Assert.Equal("Mailgun", await command.ExecuteScalarAsync());
            }

            await using var fresh = new AdminDbContext(
                new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(connection).Options
            );
            var repository = new AdminRepository(fresh);
            var service = new IntegrationAdminService(
                repository,
                repository,
                repository,
                repository,
                repository,
                TimeProvider.System,
                secretProtection: Protection
            );
            var items = await service.ListIntegrationsAsync(default);

            var legacy = Assert.Single(items, x => x.Provider == IntegrationProvider.Mailgun);
            Assert.Equal(organizationId, legacy.OrganizationId);
            Assert.Contains("Resend", legacy.ProviderDetail, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("api_key", legacy.ProviderDetail, StringComparison.OrdinalIgnoreCase);

            var resend = Assert.Single(items, x => x.Provider == IntegrationProvider.Resend);
            Assert.Contains("Resend", resend.ProviderDetail, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("no-reply@exemplo.pt", resend.ProviderDetail, StringComparison.Ordinal);
            Assert.DoesNotContain("re_teste", resend.ProviderDetail, StringComparison.Ordinal);
        }
        finally
        {
            if (created && database.StartsWith("gabineteflow_test_admin_legacy_", StringComparison.Ordinal))
            {
                await using var root = new NpgsqlConnection(server);
                await root.OpenAsync();
                await using var command = new NpgsqlCommand(
                    $"DROP DATABASE \"{database}\" WITH (FORCE)",
                    root
                );
                await command.ExecuteNonQueryAsync();
            }
        }
    }
}
