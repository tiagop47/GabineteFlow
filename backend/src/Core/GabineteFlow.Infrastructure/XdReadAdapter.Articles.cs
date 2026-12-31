using System.Data;
using System.Diagnostics;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Exceptions;
using Microsoft.Extensions.Logging;
using MySqlConnector;

namespace GabineteFlow.Infrastructure;

public sealed partial class XdReadAdapter
{
    public async Task<XdArticleCatalog> GetArticleCatalogAsync(CancellationToken ct)
    {
        if (!Configured)
        {
            throw new XdNotConfiguredException();
        }

        var timer = Stopwatch.StartNew();
        var connectionId = Guid.TryParse(settings.ConnectionId, out var configuredId)
            ? configuredId
            : Guid.Empty;
        try
        {
            var options = new MySqlConnectionStringBuilder(EffectiveConnectionString)
            {
                ConnectionTimeout = 3,
                DefaultCommandTimeout = 3,
            };
            connectionId = ConnectionId;
            await using var connection = new MySqlConnection(options.ConnectionString);
            await connection.OpenAsync(ct);
            await using (var mode = new MySqlCommand("SET TRANSACTION READ ONLY", connection))
            {
                await mode.ExecuteNonQueryAsync(ct);
            }

            await using var transaction = await connection.BeginTransactionAsync(
                IsolationLevel.RepeatableRead,
                ct
            );
            var families = new List<XdFamilyRow>();
            await using (
                var command = new MySqlCommand(
                    "SELECT Id, Description, IdParent, ParentOrder, Inactive FROM itemsgroups ORDER BY Id",
                    connection,
                    transaction
                )
            )
            await using (var reader = await command.ExecuteReaderAsync(ct))
            {
                while (await reader.ReadAsync(ct))
                {
                    families.Add(
                        new XdFamilyRow(
                            reader.GetInt32(0),
                            reader.IsDBNull(1) ? null : reader.GetString(1),
                            reader.IsDBNull(2) ? 0 : reader.GetInt32(2),
                            reader.IsDBNull(3) ? 0 : reader.GetInt32(3),
                            reader.IsDBNull(4) || !reader.GetBoolean(4)
                        )
                    );
                }
            }

            var articles = new List<XdArticleRow>();
            await using (
                var command = new MySqlCommand(
                    """
                    SELECT i.KeyId, i.Description, i.RetailPrice1, t.Tax, i.ItemType, i.GroupId, i.Discontinued
                    FROM items i LEFT JOIN xconfigtaxes t ON t.Id = i.Tax1 ORDER BY i.KeyId
                    """,
                    connection,
                    transaction
                )
            )
            await using (var reader = await command.ExecuteReaderAsync(ct))
            {
                while (await reader.ReadAsync(ct))
                {
                    articles.Add(
                        new XdArticleRow(
                            reader.IsDBNull(0) ? null : reader.GetString(0),
                            reader.IsDBNull(1) ? null : reader.GetString(1),
                            reader.IsDBNull(2) ? null : reader.GetDecimal(2),
                            reader.IsDBNull(3) ? null : reader.GetDecimal(3),
                            reader.IsDBNull(4) ? -1 : reader.GetInt32(4),
                            reader.IsDBNull(5) ? null : reader.GetInt32(5),
                            !reader.IsDBNull(6) && reader.GetBoolean(6)
                        )
                    );
                }
            }

            var result = XdArticleCatalogMapper.Map(connectionId, families, articles);
            await transaction.CommitAsync(ct);
            LogArticleCatalogSucceeded(
                logger,
                result.Families.Count,
                result.Articles.Count,
                result.Skipped,
                connectionId,
                timer.ElapsedMilliseconds
            );
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(
                "XD GetArticleCatalog failed connection={ConnectionId} errorType={ErrorType} durationMs={DurationMs}",
                connectionId,
                ex.GetType().Name,
                timer.ElapsedMilliseconds
            );
            throw new XdUnavailableException();
        }
    }

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "XD GetArticleCatalog succeeded families={Families} articles={Articles} skipped={Skipped} connection={ConnectionId} durationMs={DurationMs}"
    )]
    internal static partial void LogArticleCatalogSucceeded(
        ILogger logger,
        int families,
        int articles,
        int skipped,
        Guid connectionId,
        long durationMs
    );
}
