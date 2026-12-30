using System.Data;
using GabineteFlow.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Communications;

/// <summary>SMS credits each organization may spend from the platform's uSendit account.
/// Each operation runs in its own short transaction on a separate connection: a debit survives a later
/// rollback or crash of the caller, and the row lock on the wallet serializes concurrent sends.</summary>
internal sealed class SmsCreditService(NpgsqlDataSource dataSource, TimeProvider clock)
    : ISmsCredits,
        ISmsCreditAdministration
{
    public const string SystemActor = "system";
    private const string Wallets = CommunicationsSchema.Name + ".sms_wallets";
    private const string Ledger = CommunicationsSchema.Name + ".sms_ledger";

    public async Task<bool> TryReserveAsync(
        Guid organizationId,
        Guid messageId,
        int credits,
        CancellationToken ct
    )
    {
        if (credits <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(credits));
        }

        return await InTransactionAsync(
            async (connection, tx) =>
            {
                // Lock the wallet row first so concurrent reserves, retries, refunds and settlements serialize.
                var balance = await LockWalletAsync(connection, tx, organizationId, ct);
                if (balance is null)
                {
                    return (false, false);
                }

                // Already reserved by an earlier attempt (even if the remaining balance is now 0): keep it,
                // unless it was already refunded or settled.
                if (await ReservedAsync(connection, tx, organizationId, messageId, ct) is not null)
                {
                    return (
                        !await HasEntryAsync(
                            connection,
                            tx,
                            organizationId,
                            messageId,
                            SmsLedgerKind.Refund,
                            ct
                        )
                            && !await HasEntryAsync(
                                connection,
                                tx,
                                organizationId,
                                messageId,
                                SmsLedgerKind.Settle,
                                ct
                            ),
                        false
                    );
                }

                if (balance.Value < credits)
                {
                    return (false, false);
                }

                var after = await ScalarAsync(
                    connection,
                    tx,
                    $"""
                    UPDATE {Wallets} SET "Balance" = "Balance" - $1, "UpdatedAt" = $2
                    WHERE "OrganizationId" = $3 AND "Balance" >= $1 RETURNING "Balance"
                    """,
                    ct,
                    credits,
                    clock.GetUtcNow(),
                    organizationId
                );
                if (after is null)
                {
                    return (false, false);
                }

                var inserted = await InsertEntryAsync(
                    connection,
                    tx,
                    organizationId,
                    -credits,
                    SmsLedgerKind.Reserve,
                    "Envio de SMS",
                    messageId,
                    SystemActor,
                    after.Value,
                    ct
                );
                return (inserted, inserted);
            },
            ct
        );
    }

    public async Task<IReadOnlyList<(Guid OrganizationId, Guid MessageId)>> ListPendingRefundsAsync(
        DbContext db,
        int batchSize,
        CancellationToken ct
    )
    {
        return (
            await PendingRefunds(db)
                .OrderBy(x => x.FailedAt ?? x.CreatedAt)
                .ThenBy(x => x.Id)
                .Select(x => new { x.OrganizationId, x.Id })
                .Take(batchSize)
                .ToListAsync(ct)
        )
            .Select(x => (x.OrganizationId, x.Id))
            .ToArray();
    }

    internal static IQueryable<OutboxMessage> PendingRefunds(DbContext db)
    {
        var ledger = db.Set<SmsLedgerEntry>();
        // Failed or cancelled SMS without acceptance evidence are terminal; the outstanding debit is the durable work item.
        return db.Set<OutboxMessage>()
            .Where(message =>
                message.Channel == "sms"
                && (
                    message.Status == OutboxMessageStatus.Failed
                    || message.Status == OutboxMessageStatus.Cancelled
                )
                && message.AcceptedAt == null
                && message.ExternalMessageId == null
                && ledger.Any(entry =>
                    entry.OrganizationId == message.OrganizationId
                    && entry.MessageId == message.Id
                    && entry.Kind == SmsLedgerKind.Reserve
                )
                && !ledger.Any(entry =>
                    entry.OrganizationId == message.OrganizationId
                    && entry.MessageId == message.Id
                    && (entry.Kind == SmsLedgerKind.Refund || entry.Kind == SmsLedgerKind.Settle)
                )
            );
    }

    public async Task<
        IReadOnlyList<(Guid OrganizationId, Guid MessageId, int? CreditsSpent)>
    > ListPendingSettlementsAsync(DbContext db, int batchSize, CancellationToken ct)
    {
        return (
            await PendingSettlements(db)
                .OrderBy(x => x.AcceptedAt ?? x.CreatedAt)
                .ThenBy(x => x.Id)
                .Select(x => new
                {
                    x.OrganizationId,
                    x.Id,
                    x.CreditsSpent,
                })
                .Take(batchSize)
                .ToListAsync(ct)
        ).Select(x => (x.OrganizationId, x.Id, x.CreditsSpent)).ToArray();
    }

    internal static IQueryable<OutboxMessage> PendingSettlements(DbContext db)
    {
        var ledger = db.Set<SmsLedgerEntry>();
        // Accepted SMS whose reservation was never settled: the durable work item of a lost settlement.
        return db.Set<OutboxMessage>()
            .Where(message =>
                message.Channel == "sms"
                && (
                    message.Status == OutboxMessageStatus.Accepted
                    || message.Status == OutboxMessageStatus.Delivered
                )
                && ledger.Any(entry =>
                    entry.OrganizationId == message.OrganizationId
                    && entry.MessageId == message.Id
                    && entry.Kind == SmsLedgerKind.Reserve
                )
                && !ledger.Any(entry =>
                    entry.OrganizationId == message.OrganizationId
                    && entry.MessageId == message.Id
                    && (entry.Kind == SmsLedgerKind.Refund || entry.Kind == SmsLedgerKind.Settle)
                )
            );
    }

    public Task RefundAsync(Guid organizationId, Guid messageId, string reason, CancellationToken ct)
    {
        return InTransactionAsync(
            async (connection, tx) =>
                (true, await RefundInTransactionAsync(connection, tx, organizationId, messageId, reason, ct)),
            ct
        );
    }

    // Dispatch calls this inside the transaction that marks a message Failed so a crash after commit never
    // leaves reserved SMS credits un-refunded. Lock order: outbox -> quotas/reservations -> sms_wallets.
    internal async Task<bool> RefundInTransactionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction tx,
        Guid organizationId,
        Guid messageId,
        string reason,
        CancellationToken ct
    )
    {
        if (await LockWalletAsync(connection, tx, organizationId, ct) is null)
        {
            return false;
        }

        var reserved = await ReservedAsync(connection, tx, organizationId, messageId, ct);
        if (
            reserved is null
            || await HasEntryAsync(connection, tx, organizationId, messageId, SmsLedgerKind.Refund, ct)
            || await HasEntryAsync(connection, tx, organizationId, messageId, SmsLedgerKind.Settle, ct)
        )
        {
            return false;
        }

        var after = await CreditAsync(connection, tx, organizationId, reserved.Value, ct);
        return await InsertEntryAsync(
            connection,
            tx,
            organizationId,
            reserved.Value,
            SmsLedgerKind.Refund,
            Reason(reason),
            messageId,
            SystemActor,
            after,
            ct
        );
    }

    public Task SettleAsync(Guid organizationId, Guid messageId, int? creditsSpent, CancellationToken ct)
    {
        return InTransactionAsync(
            async (connection, tx) =>
            {
                var balance = await LockWalletAsync(connection, tx, organizationId, ct);
                if (balance is null)
                {
                    return (true, false);
                }

                var reserved = await ReservedAsync(connection, tx, organizationId, messageId, ct);
                if (
                    reserved is null
                    || await HasEntryAsync(
                        connection,
                        tx,
                        organizationId,
                        messageId,
                        SmsLedgerKind.Refund,
                        ct
                    )
                    || await HasEntryAsync(
                        connection,
                        tx,
                        organizationId,
                        messageId,
                        SmsLedgerKind.Settle,
                        ct
                    )
                )
                {
                    return (true, false);
                }

                // Positive difference returns unused credits; negative charges what the provider billed above the
                // estimate, capped at the available balance so the wallet never goes negative.
                var actual = creditsSpent ?? reserved.Value;
                var difference = reserved.Value - Math.Max(0, actual);
                var applied =
                    difference < 0 ? -Math.Min(Math.Max(0, balance.Value), -difference) : difference;
                var after = await CreditAsync(connection, tx, organizationId, applied, ct);
                return (
                    true,
                    await InsertEntryAsync(
                        connection,
                        tx,
                        organizationId,
                        applied,
                        SmsLedgerKind.Settle,
                        $"Acerto com o fornecedor: {actual} crédito(s) cobrados",
                        messageId,
                        SystemActor,
                        after,
                        ct
                    )
                );
            },
            ct
        );
    }

    public async Task<int?> BalanceAsync(Guid organizationId, CancellationToken ct)
    {
        await using var command = dataSource.CreateCommand(
            $"""SELECT "Balance" FROM {Wallets} WHERE "OrganizationId" = $1"""
        );
        command.Parameters.Add(new NpgsqlParameter { Value = organizationId });
        return await command.ExecuteScalarAsync(ct) is int balance ? balance : null;
    }

    public async Task<int> AdjustAsync(
        string actorId,
        Guid organizationId,
        int amount,
        string reason,
        Guid requestId,
        CancellationToken ct
    )
    {
        if (organizationId == Guid.Empty)
        {
            throw new DomainException("Organização inválida.");
        }

        if (requestId == Guid.Empty)
        {
            throw new DomainException("Identificador de pedido inválido.");
        }

        if (amount == 0 || amount is < -1_000_000 or > 1_000_000)
        {
            throw new DomainException(
                "Indique uma quantidade de créditos diferente de zero (máx. 1 000 000)."
            );
        }

        if (string.IsNullOrWhiteSpace(actorId))
        {
            throw new DomainException("Operador inválido.");
        }

        var why = Reason(reason);
        var balance = 0;
        await InTransactionAsync(
            async (connection, tx) =>
            {
                await using (
                    var create = new NpgsqlCommand(
                        $"""
                        INSERT INTO {Wallets} ("OrganizationId", "Balance", "UpdatedAt") VALUES ($1, 0, $2) ON CONFLICT DO NOTHING
                        """,
                        connection,
                        tx
                    )
                )
                {
                    create.Parameters.Add(new NpgsqlParameter { Value = organizationId });
                    create.Parameters.Add(new NpgsqlParameter { Value = clock.GetUtcNow() });
                    await create.ExecuteNonQueryAsync(ct);
                }

                // Serialize replays with this wallet's adjustments, including its first movement.
                await LockWalletAsync(connection, tx, organizationId, ct);
                await using (
                    var replay = new NpgsqlCommand(
                        $"""
                        SELECT "Amount", "Reason", "ActorId", "BalanceAfter" FROM {Ledger}
                        WHERE "OrganizationId" = $1 AND "RequestId" = $2
                        """,
                        connection,
                        tx
                    )
                )
                {
                    replay.Parameters.Add(new NpgsqlParameter { Value = organizationId });
                    replay.Parameters.Add(new NpgsqlParameter { Value = requestId });
                    await using var row = await replay.ExecuteReaderAsync(ct);
                    if (await row.ReadAsync(ct))
                    {
                        if (
                            row.GetInt32(0) != amount
                            || row.GetString(1) != why
                            || row.GetString(2) != actorId
                        )
                        {
                            throw new ConflictException("Este pedido já foi usado para outro ajuste.");
                        }

                        balance = row.GetInt32(3);
                        return (true, false);
                    }
                }

                balance =
                    amount > 0
                        ? await CreditAsync(connection, tx, organizationId, amount, ct)
                        : await ScalarAsync(
                            connection,
                            tx,
                            $"""
                            UPDATE {Wallets} SET "Balance" = "Balance" + $1, "UpdatedAt" = $2
                            WHERE "OrganizationId" = $3 AND "Balance" + $1 >= 0 RETURNING "Balance"
                            """,
                            ct,
                            amount,
                            clock.GetUtcNow(),
                            organizationId
                        )
                            ?? throw new DomainException(
                                "Não é possível retirar mais créditos do que o saldo disponível."
                            );
                var inserted = await InsertEntryAsync(
                    connection,
                    tx,
                    organizationId,
                    amount,
                    amount > 0 ? SmsLedgerKind.Credit : SmsLedgerKind.Debit,
                    why,
                    null,
                    actorId,
                    balance,
                    ct,
                    requestId
                );
                if (!inserted)
                {
                    throw new ConflictException("Este pedido já foi usado para outro ajuste.");
                }

                return (true, true);
            },
            ct
        );
        return balance;
    }

    public async Task<IReadOnlyList<SmsWalletView>> ListAsync(CancellationToken ct)
    {
        await using var command = dataSource.CreateCommand(
            $"""SELECT "OrganizationId", "Balance", "UpdatedAt" FROM {Wallets}"""
        );
        await using var reader = await command.ExecuteReaderAsync(ct);
        var wallets = new List<SmsWalletView>();
        while (await reader.ReadAsync(ct))
        {
            wallets.Add(
                new SmsWalletView(
                    reader.GetGuid(0),
                    reader.GetInt32(1),
                    reader.GetFieldValue<DateTimeOffset>(2)
                )
            );
        }

        return wallets;
    }

    public async Task<IReadOnlyList<SmsLedgerView>> LedgerAsync(
        Guid organizationId,
        int take,
        CancellationToken ct
    )
    {
        await using var command = dataSource.CreateCommand(
            $"""
            SELECT "At", "Kind", "Amount", "BalanceAfter", "Reason", "MessageId", "ActorId" FROM {Ledger}
            WHERE "OrganizationId" = $1 ORDER BY "At" DESC LIMIT $2
            """
        );
        command.Parameters.Add(new NpgsqlParameter { Value = organizationId });
        command.Parameters.Add(new NpgsqlParameter { Value = Math.Clamp(take, 1, 500) });
        await using var reader = await command.ExecuteReaderAsync(ct);
        var entries = new List<SmsLedgerView>();
        while (await reader.ReadAsync(ct))
        {
            entries.Add(
                new SmsLedgerView(
                    reader.GetFieldValue<DateTimeOffset>(0),
                    Enum.Parse<SmsLedgerKind>(reader.GetString(1)),
                    reader.GetInt32(2),
                    reader.GetInt32(3),
                    reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetGuid(5),
                    reader.GetString(6)
                )
            );
        }

        return entries;
    }

    private static string Reason(string reason)
    {
        return string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 200
            ? throw new DomainException("Indique o motivo (até 200 caracteres).")
            : reason.Trim();
    }

    private async Task<int> CreditAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction tx,
        Guid organizationId,
        int amount,
        CancellationToken ct
    )
    {
        return await ScalarAsync(
                connection,
                tx,
                $"""
                UPDATE {Wallets} SET "Balance" = "Balance" + $1, "UpdatedAt" = $2 WHERE "OrganizationId" = $3 RETURNING "Balance"
                """,
                ct,
                amount,
                clock.GetUtcNow(),
                organizationId
            ) ?? throw new NotFoundException();
    }

    private static Task<int?> LockWalletAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction tx,
        Guid organizationId,
        CancellationToken ct
    )
    {
        return ScalarAsync(
            connection,
            tx,
            $"""SELECT "Balance" FROM {Wallets} WHERE "OrganizationId" = $1 FOR UPDATE""",
            ct,
            organizationId
        );
    }

    private static async Task<int?> ReservedAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction tx,
        Guid organizationId,
        Guid messageId,
        CancellationToken ct
    )
    {
        return await ScalarAsync(
            connection,
            tx,
            $"""SELECT -"Amount" FROM {Ledger} WHERE "OrganizationId" = $1 AND "MessageId" = $2 AND "Kind" = $3""",
            ct,
            organizationId,
            messageId,
            nameof(SmsLedgerKind.Reserve)
        );
    }

    private static async Task<bool> HasEntryAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction tx,
        Guid organizationId,
        Guid messageId,
        SmsLedgerKind kind,
        CancellationToken ct
    )
    {
        return await ScalarAsync(
            connection,
            tx,
            $"""SELECT 1 FROM {Ledger} WHERE "OrganizationId" = $1 AND "MessageId" = $2 AND "Kind" = $3""",
            ct,
            organizationId,
            messageId,
            kind.ToString()
        )
            is not null;
    }

    private async Task<bool> InsertEntryAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction tx,
        Guid organizationId,
        int amount,
        SmsLedgerKind kind,
        string reason,
        Guid? messageId,
        string actorId,
        int balanceAfter,
        CancellationToken ct,
        Guid? requestId = null
    )
    {
        await using var command = new NpgsqlCommand(
            $"""
            INSERT INTO {Ledger} ("Id", "OrganizationId", "Amount", "Kind", "Reason", "MessageId", "ActorId", "BalanceAfter", "At", "RequestId")
            VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10) ON CONFLICT DO NOTHING
            """,
            connection,
            tx
        );
        foreach (
            var value in new object?[]
            {
                Guid.NewGuid(),
                organizationId,
                amount,
                kind.ToString(),
                reason,
                messageId,
                actorId,
                balanceAfter,
                clock.GetUtcNow(),
            }
        )
        {
            command.Parameters.Add(new NpgsqlParameter { Value = value ?? DBNull.Value });
        }

        command.Parameters.Add(
            new NpgsqlParameter
            {
                NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Uuid,
                Value = (object?)requestId ?? DBNull.Value,
            }
        );
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    private static async Task<int?> ScalarAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction tx,
        string sql,
        CancellationToken ct,
        params object[] parameters
    )
    {
        await using var command = new NpgsqlCommand(sql, connection, tx);
        foreach (var value in parameters)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = value });
        }

        return await command.ExecuteScalarAsync(ct) is int value2 ? value2 : null;
    }

    /// <summary>Runs one movement; the callback returns (result, commit). Not committing undoes its writes.</summary>
    private async Task<bool> InTransactionAsync(
        Func<NpgsqlConnection, NpgsqlTransaction, Task<(bool Result, bool Commit)>> work,
        CancellationToken ct
    )
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var (result, commit) = await work(connection, tx);
        if (commit)
        {
            await tx.CommitAsync(ct);
        }
        else
        {
            await tx.RollbackAsync(ct);
        }

        return result;
    }
}
