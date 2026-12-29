using System.Reflection;
using GabineteFlow.Api;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed class MigrationCheckTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public async Task Check_on_current_schema_is_read_only_and_returns_zero()
    {
        await Check(fixture.Connection, 0);
    }

    [PostgresFact]
    public async Task Check_refuses_an_application_older_than_the_database_schema()
    {
        await using var connection = new NpgsqlConnection(fixture.Connection);
        await connection.OpenAsync();
        const string marker = "99991231235959_FutureVersionTest";
        await using (
            var insert = new NpgsqlCommand(
                "INSERT INTO \"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") VALUES (@id, '10.0.9')",
                connection
            )
        )
        {
            insert.Parameters.AddWithValue("id", marker);
            await insert.ExecuteNonQueryAsync();
        }

        try
        {
            await Check(fixture.Connection, 3);
        }
        finally
        {
            await using var delete = new NpgsqlCommand(
                "DELETE FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" = @id",
                connection
            );
            delete.Parameters.AddWithValue("id", marker);
            await delete.ExecuteNonQueryAsync();
        }
    }

    [PostgresFact]
    public async Task Check_on_empty_database_returns_two_without_creating_tables()
    {
        var name = "gabineteflow_test_mig_chk_" + Guid.NewGuid().ToString("N");
        var created = false;
        await using var root = new NpgsqlConnection(fixture.Connection);
        await root.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", root))
        {
            await create.ExecuteNonQueryAsync();
            created = true;
        }

        try
        {
            await Check(
                new NpgsqlConnectionStringBuilder(fixture.Connection) { Database = name }.ConnectionString,
                2
            );
        }
        finally
        {
            if (created && name.StartsWith("gabineteflow_test_", StringComparison.Ordinal))
            {
                await using var drop = new NpgsqlCommand($"DROP DATABASE \"{name}\" WITH (FORCE)", root);
                await drop.ExecuteNonQueryAsync();
            }
        }
    }

    [PostgresFact]
    public async Task Check_in_tenant_mode_reports_a_pending_admin_migration()
    {
        await Check(fixture.Connection, 0, true);
        await using var connection = new NpgsqlConnection(fixture.Connection);
        await connection.OpenAsync();
        var adminMigration = typeof(GabineteFlow.Admin.Core.Persistence.AdminDbContext)
            .Assembly.GetTypes()
            .Select(type =>
                type.GetCustomAttribute<Microsoft.EntityFrameworkCore.Migrations.MigrationAttribute>()?.Id
            )
            .OfType<string>()
            .Order()
            .Last();
        await using (
            var remove = new NpgsqlCommand(
                "DELETE FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" = @id",
                connection
            )
        )
        {
            remove.Parameters.AddWithValue("id", adminMigration);
            Assert.Equal(1, await remove.ExecuteNonQueryAsync());
        }

        try
        {
            await Check(fixture.Connection, 2, true);
        }
        finally
        {
            await using var restore = new NpgsqlCommand(
                "INSERT INTO \"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") VALUES (@id, '10.0.9')",
                connection
            );
            restore.Parameters.AddWithValue("id", adminMigration);
            await restore.ExecuteNonQueryAsync();
        }
    }

    private static async Task Check(string connection, int expectedCode, bool tenancy = false)
    {
        var builder = WebApplication.CreateBuilder(
            new WebApplicationOptions { EnvironmentName = "Production" }
        );
        builder.Configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["Tenancy:Enabled"] = tenancy ? "true" : "false",
                ["Clinic:Id"] = Guid.NewGuid().ToString(),
            }
        );
        builder.Services.AddDbContext<ApplicationDbContext>(o => o.UseNpgsql(connection));
        await using var app = builder.Build();
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var before = (await db.Database.GetAppliedMigrationsAsync()).ToArray();
        var previousExitCode = Environment.ExitCode;
        try
        {
            Assert.True(await app.ExecuteCliCommandsAsync(["--check-migrations"]));
            Assert.Equal(expectedCode, Environment.ExitCode);
            Assert.Equal(before, (await db.Database.GetAppliedMigrationsAsync()).ToArray());
            if (expectedCode == 2 && !tenancy)
            {
                Assert.Empty(
                    await db
                        .Database.SqlQueryRaw<string>(
                            "SELECT table_name AS \"Value\" FROM information_schema.tables WHERE table_schema = 'public'"
                        )
                        .ToListAsync()
                );
            }
        }
        finally
        {
            Environment.ExitCode = previousExitCode;
        }
    }
}
