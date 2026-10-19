using System.Data;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Exceptions;
using GabineteFlow.Communications;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Admin.Core.Credits;

public sealed record SmsWalletView(Guid OrganizationId, string OrganizationName, int Balance, DateTimeOffset? UpdatedAt);

public sealed record SmsLedgerView(
    DateTimeOffset At, SmsLedgerKind Kind, int Amount, int BalanceAfter, string Reason, Guid? MessageId, string ActorId);

/// <summary>SMS credits each organization may spend from the platform's uSendit account.
/// Each operation runs in its own short transaction on a separate context: a debit survives a later
/// rollback or crash of the caller, and the row lock on the wallet serializes concurrent sends.</summary>
public sealed class SmsCreditService(DbContextOptions<AdminDbContext> options, TimeProvider clock) : ISmsCredits
{
    public const string SystemActor = "system";

    public async Task<bool> TryReserveAsync(Guid organizationId, Guid messageId, int credits, CancellationToken ct)
    {
        if (credits <= 0)
            throw new ArgumentOutOfRangeException(nameof(credits));
        return await InTransactionAsync(async db =>
        {
            // Lock and debit first: concurrent reservations of one wallet queue behind this row lock.
            var after = await ScalarAsync(db, """
                UPDATE admin.sms_wallets SET "Balance" = "Balance" - {0}, "UpdatedAt" = {1}
                WHERE "OrganizationId" = {2} AND "Balance" >= {0}
                RETURNING "Balance" AS "Value"
                """, credits, clock.GetUtcNow(), organizationId);
            if (after is null)
                return (false, false);
            var inserted = await InsertEntryAsync(db, organizationId, -credits, SmsLedgerKind.Reserve, "Envio de SMS", messageId, SystemActor, after.Value);
            if (inserted)
                return (true, true);
            // Already reserved by an earlier attempt: undo this debit and keep the first — unless that reservation
            // was returned, in which case the message cannot be charged again and must not be sent.
            return (!await HasEntryAsync(db, messageId, SmsLedgerKind.Refund, ct), false);
        }, ct);
    }

    public Task RefundAsync(Guid organizationId, Guid messageId, string reason, CancellationToken ct) =>
        InTransactionAsync(async db =>
        {
            var reserved = await ReservedAsync(db, messageId, ct);
            if (reserved is null || await HasEntryAsync(db, messageId, SmsLedgerKind.Refund, ct)
                || await HasEntryAsync(db, messageId, SmsLedgerKind.Settle, ct))
                return (true, false);
            var after = await CreditAsync(db, organizationId, reserved.Value);
            var inserted = await InsertEntryAsync(db, organizationId, reserved.Value, SmsLedgerKind.Refund, Reason(reason), messageId, SystemActor, after);
            return (true, inserted);
        }, ct);

    public Task SettleAsync(Guid organizationId, Guid messageId, int creditsSpent, CancellationToken ct) =>
        InTransactionAsync(async db =>
        {
            var reserved = await ReservedAsync(db, messageId, ct);
            if (reserved is null || await HasEntryAsync(db, messageId, SmsLedgerKind.Refund, ct))
                return (true, false);
            // Positive difference returns unused credits; negative charges what the provider billed above the estimate.
            var difference = reserved.Value - Math.Max(0, creditsSpent);
            var after = await CreditAsync(db, organizationId, difference);
            var inserted = await InsertEntryAsync(db, organizationId, difference, SmsLedgerKind.Settle,
                $"Acerto com o fornecedor: {creditsSpent} crédito(s) cobrados", messageId, SystemActor, after);
            return (true, inserted);
        }, ct);

    public async Task<int?> BalanceAsync(Guid organizationId, CancellationToken ct)
    {
        await using var db = new AdminDbContext(options);
        return await db.SmsWallets.AsNoTracking().Where(x => x.OrganizationId == organizationId)
            .Select(x => (int?)x.Balance).SingleOrDefaultAsync(ct);
    }

    /// <summary>Operator assigns (positive) or withdraws (negative) credits, always with a reason.</summary>
    public async Task<int> AdjustAsync(string actorId, Guid organizationId, int amount, string reason, CancellationToken ct)
    {
        if (amount == 0 || Math.Abs(amount) > 1_000_000)
            throw new AdminDomainException("Indique uma quantidade de créditos diferente de zero (máx. 1 000 000).");
        var why = Reason(reason);
        if (string.IsNullOrWhiteSpace(actorId))
            throw new AdminDomainException("Operador inválido.");
        var balance = 0;
        await InTransactionAsync(async db =>
        {
            if (!await db.Organizations.AnyAsync(x => x.Id == organizationId, ct))
                throw new AdminNotFoundException();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO admin.sms_wallets ("OrganizationId", "Balance", "UpdatedAt")
                VALUES ({organizationId}, 0, {clock.GetUtcNow()}) ON CONFLICT DO NOTHING
                """, ct);
            var after = amount > 0
                ? await CreditAsync(db, organizationId, amount)
                : await ScalarAsync(db, """
                    UPDATE admin.sms_wallets SET "Balance" = "Balance" + {0}, "UpdatedAt" = {1}
                    WHERE "OrganizationId" = {2} AND "Balance" + {0} >= 0 RETURNING "Balance" AS "Value"
                    """, amount, clock.GetUtcNow(), organizationId)
                  ?? throw new AdminDomainException("Não é possível retirar mais créditos do que o saldo disponível.");
            balance = after;
            await InsertEntryAsync(db, organizationId, amount, amount > 0 ? SmsLedgerKind.Credit : SmsLedgerKind.Debit, why, null, actorId, after);
            return (true, true);
        }, ct);
        return balance;
    }

    public async Task<IReadOnlyList<SmsWalletView>> ListAsync(CancellationToken ct)
    {
        await using var db = new AdminDbContext(options);
        return await (
            from organization in db.Organizations.AsNoTracking()
            join wallet in db.SmsWallets.AsNoTracking() on organization.Id equals wallet.OrganizationId into wallets
            from wallet in wallets.DefaultIfEmpty()
            orderby organization.LegalName
            select new SmsWalletView(
                organization.Id,
                organization.TradeName ?? organization.LegalName,
                wallet == null ? 0 : wallet.Balance,
                wallet == null ? null : wallet.UpdatedAt)
        ).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<SmsLedgerView>> LedgerAsync(Guid organizationId, int take, CancellationToken ct)
    {
        await using var db = new AdminDbContext(options);
        return await db.SmsLedger.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId)
            .OrderByDescending(x => x.At).Take(Math.Clamp(take, 1, 500))
            .Select(x => new SmsLedgerView(x.At, x.Kind, x.Amount, x.BalanceAfter, x.Reason, x.MessageId, x.ActorId))
            .ToListAsync(ct);
    }

    private static string Reason(string reason) =>
        string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 200
            ? throw new AdminDomainException("Indique o motivo (até 200 caracteres).")
            : reason.Trim();

    private async Task<int> CreditAsync(AdminDbContext db, Guid organizationId, int amount) =>
        await ScalarAsync(db, """
            UPDATE admin.sms_wallets SET "Balance" = "Balance" + {0}, "UpdatedAt" = {1}
            WHERE "OrganizationId" = {2} RETURNING "Balance" AS "Value"
            """, amount, clock.GetUtcNow(), organizationId)
        ?? throw new AdminNotFoundException("A organização não tem carteira de SMS.");

    private static Task<int?> ReservedAsync(AdminDbContext db, Guid messageId, CancellationToken ct) =>
        db.SmsLedger.Where(x => x.MessageId == messageId && x.Kind == SmsLedgerKind.Reserve)
            .Select(x => (int?)-x.Amount).SingleOrDefaultAsync(ct);

    private static Task<bool> HasEntryAsync(AdminDbContext db, Guid messageId, SmsLedgerKind kind, CancellationToken ct) =>
        db.SmsLedger.AnyAsync(x => x.MessageId == messageId && x.Kind == kind, ct);

    private async Task<bool> InsertEntryAsync(AdminDbContext db, Guid organizationId, int amount, SmsLedgerKind kind,
        string reason, Guid? messageId, string actorId, int balanceAfter)
    {
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO admin.sms_ledger ("Id", "OrganizationId", "Amount", "Kind", "Reason", "MessageId", "ActorId", "BalanceAfter", "At")
            VALUES ({Guid.NewGuid()}, {organizationId}, {amount}, {kind.ToString()}, {reason}, {messageId}, {actorId}, {balanceAfter}, {clock.GetUtcNow()})
            ON CONFLICT DO NOTHING
            """);
        return inserted == 1;
    }

    private static async Task<int?> ScalarAsync(AdminDbContext db, string sql, params object[] parameters)
    {
        var rows = await db.Database.SqlQueryRaw<int>(sql, parameters).ToListAsync();
        return rows.Count == 0 ? null : rows[0];
    }

    /// <summary>Runs one movement; the callback returns (result, commit). Not committing undoes its writes.</summary>
    private async Task<bool> InTransactionAsync(Func<AdminDbContext, Task<(bool Result, bool Commit)>> work, CancellationToken ct)
    {
        await using var db = new AdminDbContext(options);
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var (result, commit) = await work(db);
            if (commit)
                await tx.CommitAsync(ct);
            else
                await tx.RollbackAsync(ct);
            return result;
        });
    }
}
