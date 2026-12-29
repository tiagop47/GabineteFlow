using GabineteFlow.Api;
using Npgsql;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class AdminReadPoolTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public async Task Admin_reads_do_not_wait_for_the_pool_held_by_the_current_transaction()
    {
        // One connection per pool is the tightest case: a shared pool would time out waiting for itself.
        var clinic = new NpgsqlConnectionStringBuilder(fixture.Connection)
        {
            MaxPoolSize = 1,
            Timeout = 2,
            ApplicationName = $"pool-{Guid.NewGuid():N}",
        }.ConnectionString;

        await using var save = new NpgsqlConnection(clinic);
        await save.OpenAsync();
        await using var transaction = await save.BeginTransactionAsync();

        await using (var shared = new NpgsqlConnection(clinic))
        {
            await Assert.ThrowsAsync<NpgsqlException>(() => shared.OpenAsync());
        }

        var separate = DependencyInjection.AdminReadPool(clinic);
        Assert.Equal(1, new NpgsqlConnectionStringBuilder(separate).MaxPoolSize);
        await using var read = new NpgsqlConnection(separate);
        await read.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT 1", read);
        Assert.Equal(1, await command.ExecuteScalarAsync());
    }
}
