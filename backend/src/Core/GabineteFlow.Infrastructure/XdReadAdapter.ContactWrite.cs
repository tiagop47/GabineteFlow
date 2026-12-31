using System.Diagnostics;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using Microsoft.Extensions.Logging;
using MySqlConnector;

namespace GabineteFlow.Infrastructure;

public sealed partial class XdReadAdapter
{
    // Fixed statements: never a column from input, never INSERT or DELETE, never another field. The XD itself does not
    // change the stamp on a direct write, and it is what tells it the record changed.
    private const string SelectContactForUpdate =
        "SELECT ContactEmail, Email1, MobilePhone1, MobilePhone2, Phone1, Phone2 FROM entities "
        + "WHERE Id = @id AND KeyId = @key AND EntityType = @type AND Inactive = 0 FOR UPDATE";

    private const string UpdateMobile =
        "UPDATE entities SET MobilePhone1 = @value, SyncStamp = CURRENT_TIMESTAMP() "
        + "WHERE Id = @id AND KeyId = @key AND EntityType = @type";

    private const string UpdateEmail =
        "UPDATE entities SET ContactEmail = @value, SyncStamp = CURRENT_TIMESTAMP() "
        + "WHERE Id = @id AND KeyId = @key AND EntityType = @type";

    private const string SelectStamp =
        "SELECT CAST(SyncStamp AS CHAR) FROM entities WHERE Id = @id AND KeyId = @key AND EntityType = @type";

    public async Task<XdContactWriteResult> WriteCustomerContactAsync(
        int customerId,
        string customerKey,
        XdContactField field,
        string? expected,
        string value,
        CancellationToken ct
    )
    {
        if (!Configured)
        {
            throw new XdNotConfiguredException();
        }

        if (!settings.ContactWriteEnabled)
        {
            throw new InvalidOperationException(
                "A escrita de contactos no XD não está ligada nesta ligação."
            );
        }

        if (!XdContactRules.Writable(field, value))
        {
            return new XdContactWriteResult(XdContactWriteOutcome.NotWritable);
        }

        var timer = Stopwatch.StartNew();
        try
        {
            var builder = new MySqlConnectionStringBuilder(EffectiveConnectionString)
            {
                ConnectionTimeout = 3,
                DefaultCommandTimeout = 3,
            };
            await using var connection = new MySqlConnection(builder.ConnectionString);
            await connection.OpenAsync(ct);
            await using var transaction = await connection.BeginTransactionAsync(ct);

            MySqlCommand Command(string sql)
            {
                var command = new MySqlCommand(sql, connection, transaction);
                command.Parameters.AddWithValue("@id", customerId);
                command.Parameters.AddWithValue("@key", customerKey);
                command.Parameters.AddWithValue("@type", EffectiveCustomerEntityType);
                return command;
            }

            string? current;
            string? target;
            await using (var select = Command(SelectContactForUpdate))
            await using (var reader = await select.ExecuteReaderAsync(ct))
            {
                if (!await reader.ReadAsync(ct))
                {
                    return new XdContactWriteResult(XdContactWriteOutcome.Changed);
                }

                target = OptionalText(
                    reader,
                    field == XdContactField.Email ? "ContactEmail" : "MobilePhone1"
                );
                current =
                    field == XdContactField.Email
                        ? XdContactRules.FirstEmail(target, OptionalText(reader, "Email1"))
                        : XdContactRules.FirstMobile(
                            target,
                            OptionalText(reader, "MobilePhone2"),
                            OptionalText(reader, "Phone1"),
                            OptionalText(reader, "Phone2")
                        );
            }

            if (!XdContactRules.Same(field, current, expected))
            {
                return new XdContactWriteResult(XdContactWriteOutcome.Changed);
            }

            if (!XdContactRules.Overwritable(field, target))
            {
                return new XdContactWriteResult(XdContactWriteOutcome.NotWritable);
            }

            await using (var update = Command(field == XdContactField.Phone ? UpdateMobile : UpdateEmail))
            {
                update.Parameters.AddWithValue("@value", value.Trim());
                if (await update.ExecuteNonQueryAsync(ct) != 1)
                {
                    return new XdContactWriteResult(XdContactWriteOutcome.Changed);
                }
            }

            string? stamp;
            await using (var read = Command(SelectStamp))
            {
                stamp = await read.ExecuteScalarAsync(ct) as string;
            }

            await transaction.CommitAsync(ct);

            LogContactWriteSucceeded(logger, field, ConnectionId, timer.ElapsedMilliseconds);
            return new XdContactWriteResult(XdContactWriteOutcome.Written, stamp);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(
                "XD contact write failed field={Field} connection={ConnectionId} errorType={ErrorType} durationMs={DurationMs}",
                field,
                ConnectionId,
                ex.GetType().Name,
                timer.ElapsedMilliseconds
            );
            throw new XdUnavailableException();
        }
    }

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "XD contact write succeeded field={Field} connection={ConnectionId} durationMs={DurationMs}"
    )]
    internal static partial void LogContactWriteSucceeded(
        ILogger logger,
        XdContactField field,
        Guid connectionId,
        long durationMs
    );
}
