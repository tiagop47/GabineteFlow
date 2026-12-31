using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Communications;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed partial class StoredSmsAdminConfigurationTests
{
    [PostgresFact]
    public async Task Downgrade_preserves_an_operator_closure_committed_while_it_waits_for_the_table()
    {
        var protection = new IntegrationSecretProtection(new EphemeralDataProtectionProvider());
        var (organization, message, _) = await SeedUnknownAsync(protection);
        await using var admin = Database();
        await using var closing = await admin.Database.BeginTransactionAsync();
        Assert.Single(
            await SmsOperatorDisposition.CloseUnknownWithoutResendAsync(
                admin,
                organization,
                DateTimeOffset.UtcNow,
                [message.Id],
                default
            )
        );
        await using var db = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(fixture.Connection).Options
        );
        await db.Database.OpenConnectionAsync();
        var pid = ((NpgsqlConnection)db.Database.GetDbConnection()).ProcessID;
        var before = db
            .Database.GetMigrations()
            .TakeWhile(x => !x.EndsWith("_SmsOperatorDisposition"))
            .Last();
        var downgrade = db.GetService<IMigrator>().MigrateAsync(before);
        try
        {
            await WaitForDowngradeLockAsync(pid);
        }
        finally
        {
            await closing.CommitAsync();
        }

        var error = await Assert.ThrowsAsync<PostgresException>(() => downgrade);
        Assert.Contains("Cannot downgrade", error.MessageText);
        Assert.True(await OperatorClosedAsync(db, message.Id));
    }

    private static async Task<bool> OperatorClosedAsync(ApplicationDbContext db, Guid messageId)
    {
        return await db
            .Database.SqlQuery<bool>(
                $"""
                SELECT "OperatorClosedAt" IS NOT NULL AS "Value"
                FROM communications.outbox_messages
                WHERE "Id" = {messageId}
                """
            )
            .SingleAsync();
    }

    private async Task WaitForDowngradeLockAsync(int pid)
    {
        await using var connection = new NpgsqlConnection(fixture.Connection);
        await connection.OpenAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var command = new NpgsqlCommand(
            "SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE pid = @pid AND wait_event_type = 'Lock')",
            connection
        );
        command.Parameters.AddWithValue("pid", pid);
        while (!(bool)(await command.ExecuteScalarAsync(timeout.Token))!)
        {
            await Task.Delay(20, timeout.Token);
        }
    }
}
