using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Communications;

internal sealed class SmsBalanceRefresh(
    IServiceScopeFactory scopes,
    SmsAccountConfiguration accounts,
    DeliveryConfiguration delivery,
    ISmsGateway gateway,
    TimeProvider clock,
    ILogger<SmsBalanceRefresh> logger
)
{
    internal static readonly TimeSpan MinimumInterval = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ProviderTimeout = TimeSpan.FromSeconds(5);

    public async Task<(SmsBalanceView Balance, bool Deferred)> RefreshAsync(
        Guid organization,
        CancellationToken ct
    )
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<ICommunicationsDatabase>().Context;
        if (
            organization == Guid.Empty
            || !accounts.StoredAccounts
            || !accounts.ProviderBalance
            || gateway is not ISmsBalanceReader reader
            || services.GetService<ISmsAccountSource>() is not { } source
        )
            return (View(null, null, null, null), false);

        var settings = await LoadAccountAsync(source, organization, ct);
        if (settings?.GetValueOrDefault(ISmsAccountSource.AccountRevisionKey) is not { } revision)
            return (View(null, null, null, null), false);
        using var account = accounts.Begin(settings);
        if (!delivery.Sms.Ready)
            return (await CurrentAsync(db, organization, revision, ct), false);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Hold the lock through authentication and persistence, including on the first read.
        var lockKey = $"sms-balance:{organization:N}";
        var acquired = await db
            .Database.SqlQuery<bool>(
                $"""SELECT pg_try_advisory_xact_lock(hashtextextended({lockKey}, 0)) AS "Value" """
            )
            .SingleAsync(ct);
        var current = await CurrentAsync(db, organization, revision, ct);
        if (!acquired || current.SmsBalanceCheckedAt > clock.GetUtcNow() - MinimumInterval)
            return (current, true);

        ct.ThrowIfCancellationRequested();
        var (credits, failure) = await ReadProviderAsync(reader, organization);
        var latestSettings = await LoadAccountAsync(source, organization, CancellationToken.None);
        var latestRevision = latestSettings?.GetValueOrDefault(ISmsAccountSource.AccountRevisionKey);
        if (latestRevision != revision)
            return (await CurrentAsync(db, organization, latestRevision, CancellationToken.None), false);
        var now = clock.GetUtcNow();
        await StoreAsync(db, organization, revision, credits, failure, now);
        await transaction.CommitAsync(CancellationToken.None);
        return (
            View(
                credits ?? current.SmsCreditsAvailable,
                credits is null ? current.SmsBalanceReadAt : now,
                now,
                failure
            ),
            false
        );
    }

    private async Task<IReadOnlyDictionary<string, string?>?> LoadAccountAsync(
        ISmsAccountSource source,
        Guid organization,
        CancellationToken ct
    )
    {
        try
        {
            return await source.LoadAsync(organization, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(
                "SMS balance account could not be read for {OrganizationId} ({ErrorType}).",
                organization,
                ex.GetType().Name
            );
            return null;
        }
    }

    private async Task<(int? Credits, string? Failure)> ReadProviderAsync(
        ISmsBalanceReader reader,
        Guid organization
    )
    {
        // Once authentication starts, a disconnected caller must not erase the attempt.
        using var timeout = new CancellationTokenSource(ProviderTimeout, clock);
        try
        {
            var (credits, _) = await reader.ReadBalanceAsync(timeout.Token);
            if (timeout.IsCancellationRequested)
                return (null, "balance_timeout");
            return credits is >= 0 ? (credits, null) : (null, "balance_unavailable");
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            return (null, "balance_timeout");
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "SMS balance failed for {OrganizationId} ({ErrorType}).",
                organization,
                ex.GetType().Name
            );
            return (null, "balance_unavailable");
        }
    }

    private static Task StoreAsync(
        DbContext db,
        Guid organization,
        string revision,
        int? credits,
        string? failure,
        DateTimeOffset now
    ) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO communications.sms_balance_readings
                ("OrganizationId", "AccountRevision", "Credits", "ReadAt", "CheckedAt", "LastError")
            VALUES ({organization}, {revision}, {credits}, {(
                credits is null ? (DateTimeOffset?)null : now
            )}, {now}, {failure})
            ON CONFLICT ("OrganizationId") DO UPDATE SET
                "Credits" = COALESCE(EXCLUDED."Credits", CASE WHEN communications.sms_balance_readings."AccountRevision" = EXCLUDED."AccountRevision" THEN communications.sms_balance_readings."Credits" END),
                "ReadAt" = COALESCE(EXCLUDED."ReadAt", CASE WHEN communications.sms_balance_readings."AccountRevision" = EXCLUDED."AccountRevision" THEN communications.sms_balance_readings."ReadAt" END),
                "AccountRevision" = EXCLUDED."AccountRevision",
                "CheckedAt" = EXCLUDED."CheckedAt",
                "LastError" = EXCLUDED."LastError"
            WHERE communications.sms_balance_readings."AccountRevision" IS DISTINCT FROM EXCLUDED."AccountRevision"
               OR communications.sms_balance_readings."CheckedAt" < EXCLUDED."CheckedAt"
            """,
            CancellationToken.None
        );

    internal static async Task<SmsBalanceView> CurrentAsync(
        DbContext db,
        Guid organization,
        string? revision,
        CancellationToken ct
    )
    {
        if (revision is null)
            return View(null, null, null, null);
        var reading = await db.Set<SmsBalanceReading>()
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.OrganizationId == organization && x.AccountRevision == revision, ct);
        return View(reading?.Credits, reading?.ReadAt, reading?.CheckedAt, reading?.LastError);
    }

    internal static SmsBalanceView View(
        int? credits,
        DateTimeOffset? readAt,
        DateTimeOffset? checkedAt,
        string? failure
    ) =>
        (failure, credits) switch
        {
            (not null, _) => new(
                credits,
                readAt,
                checkedAt,
                "falhou",
                "Não foi possível atualizar o saldo de SMS. Tente novamente dentro de instantes."
            ),
            (_, null) => new(
                null,
                readAt,
                checkedAt,
                "desconhecido",
                "Ainda não foi possível ler o saldo de SMS na uSendit."
            ),
            _ => new(credits, readAt, checkedAt, "ok", null),
        };
}
