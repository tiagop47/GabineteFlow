using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;

namespace GabineteFlow.Admin.Core.Persistence;

/// <summary>MySqlConnector implementation of <see cref="IXdConnectionTester"/> kept in Persistence.</summary>
public sealed class MySqlXdConnectionTester : IXdConnectionTester
{
    public async Task<TestIntegrationResult> TestConnectionAsync(
        ConfigureXdIntegrationRequest request,
        CancellationToken ct
    )
    {
        try
        {
            var builder = new MySqlConnector.MySqlConnectionStringBuilder
            {
                Server = request.Host.Trim(),
                Port = (uint)(request.Port > 0 ? request.Port : 3308),
                Database = string.IsNullOrWhiteSpace(request.Database) ? "xd" : request.Database.Trim(),
                UserID = request.User.Trim(),
                Password = request.Password ?? "",
                ConnectionTimeout = 3,
                DefaultCommandTimeout = 3,
                SslMode = MySqlConnector.MySqlSslMode.Preferred,
            };

            await using var conn = new MySqlConnector.MySqlConnection(builder.ConnectionString);
            await conn.OpenAsync(ct);
            var version = conn.ServerVersion;
            await conn.CloseAsync();
            return new TestIntegrationResult(
                true,
                $"Ligação bem-sucedida! Servidor XD: MariaDB/MySQL {version}",
                version
            );
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return new TestIntegrationResult(
                false,
                "Não foi possível ligar ao XD. Verifique os dados de ligação e tente novamente.",
                null
            );
        }
    }
}
