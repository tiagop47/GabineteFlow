using System.Globalization;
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
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromSeconds(15);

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
        {
            return (View(null, null, null, null), false);
        }

        var settings = await LoadAccountAsync(source, organization, ct);
        if (settings?.GetValueOrDefault(ISmsAccountSource.AccountRevisionKey) is not { } revision)
        {
            return (View(null, null, null, null), false);
        }

        using var account = accounts.Begin(settings);
        if (!delivery.Sms.Ready)
        {
            return (await CurrentAsync(db, organization, revision, ct), false);
        }

        var attemptId = Guid.NewGuid();
        if (!await ClaimAsync(db, organization, revision, attemptId, clock.GetUtcNow(), ct))
        {
            return (await CurrentAsync(db, organization, revision, ct), true);
        }

        var (credits, failure) = await ReadProviderAsync(reader, organization);
        var latestSettings = await LoadAccountAsync(source, organization, CancellationToken.None);
        var latestRevision = latestSettings?.GetValueOrDefault(ISmsAccountSource.AccountRevisionKey);
        var finishedAt = clock.GetUtcNow();
        var owned = db.Set<SmsBalanceReading>()
            .Where(x =>
                x.OrganizationId == organization && x.AttemptId == attemptId && x.InFlightUntil > finishedAt
            );
        if (latestRevision == revision)
        {
            await StoreAsync(owned, credits, failure, finishedAt);
        }
        else
        {
            await owned.ExecuteUpdateAsync(
                setters =>
                    setters
                        .SetProperty(x => x.AttemptId, (Guid?)null)
                        .SetProperty(x => x.InFlightUntil, (DateTimeOffset?)null),
                CancellationToken.None
            );
        }

        return (await CurrentAsync(db, organization, latestRevision, CancellationToken.None), false);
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
            var (credits, error) = await reader.ReadBalanceAsync(timeout.Token);
            if (timeout.IsCancellationRequested)
            {
                return ProviderFailure(organization, "balance_timeout", "balance_timeout");
            }

            return credits is >= 0
                ? (credits, null)
                : ProviderFailure(organization, SafeProviderError(error), "balance_unavailable");
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            return ProviderFailure(organization, "balance_timeout", "balance_timeout");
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

    private (int? Credits, string Failure) ProviderFailure(
        Guid organization,
        string errorCode,
        string failure
    )
    {
        logger.LogWarning(
            "SMS balance provider check failed for {OrganizationId} ({ErrorCode}).",
            organization,
            errorCode
        );
        return (null, failure);
    }

    private static string SafeProviderError(string? error)
    {
        return error switch
        {
            "usendit_authentication_refused"
            or "usendit_invalid_balance"
            or "usendit_invalid_response"
            or "usendit_not_configured"
            or "usendit_unavailable"
            or "usendit_unreachable"
            or "usendit_timeout"
            or "external_http_blocked" => error,
            _ when IsProviderHttpError(error) => error!,
            _ => "balance_unavailable",
        };
    }

    private static bool IsProviderHttpError(string? error)
    {
        const string prefix = "usendit_http_";
        return error is not null
            && error.Length == prefix.Length + 3
            && error.StartsWith(prefix, StringComparison.Ordinal)
            && int.TryParse(
                error.AsSpan(prefix.Length),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var status
            )
            && status is >= 100 and <= 599;
    }

    // The upsert commits the lease before authentication opens a connection to uSendit.
    private static async Task<bool> ClaimAsync(
        DbContext db,
        Guid organization,
        string revision,
        Guid attemptId,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        return await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO communications.sms_balance_readings AS reading
                    ("OrganizationId", "AccountRevision", "CheckedAt", "InFlightUntil", "AttemptId")
                VALUES ({organization}, {revision}, {now}, {now + LeaseDuration}, {attemptId})
                ON CONFLICT ("OrganizationId") DO UPDATE SET
                    "Credits" = CASE WHEN reading."AccountRevision" = EXCLUDED."AccountRevision" THEN reading."Credits" END,
                    "ReadAt" = CASE WHEN reading."AccountRevision" = EXCLUDED."AccountRevision" THEN reading."ReadAt" END,
                    "LastError" = CASE WHEN reading."AccountRevision" = EXCLUDED."AccountRevision" THEN reading."LastError" END,
                    "AccountRevision" = EXCLUDED."AccountRevision",
                    "CheckedAt" = EXCLUDED."CheckedAt",
                    "InFlightUntil" = EXCLUDED."InFlightUntil",
                    "AttemptId" = EXCLUDED."AttemptId"
                WHERE (reading."InFlightUntil" IS NULL OR reading."InFlightUntil" <= {now})
                  AND (reading."AccountRevision" IS DISTINCT FROM EXCLUDED."AccountRevision"
                       OR reading."CheckedAt" <= {now - MinimumInterval})
                """,
                ct
            ) == 1;
    }

    private static Task<int> StoreAsync(
        IQueryable<SmsBalanceReading> attempt,
        int? credits,
        string? failure,
        DateTimeOffset finishedAt
    )
    {
        return attempt.ExecuteUpdateAsync(
            setters =>
                setters
                    .SetProperty(x => x.Credits, x => credits ?? x.Credits)
                    .SetProperty(x => x.ReadAt, x => credits == null ? x.ReadAt : finishedAt)
                    .SetProperty(x => x.LastError, failure)
                    .SetProperty(x => x.AttemptId, (Guid?)null)
                    .SetProperty(x => x.InFlightUntil, (DateTimeOffset?)null),
            CancellationToken.None
        );
    }

    internal async Task<SmsBalanceView> CurrentAsync(
        DbContext db,
        Guid organization,
        string? revision,
        CancellationToken ct
    )
    {
        if (revision is null)
        {
            return View(null, null, null, null);
        }

        var reading = await db.Set<SmsBalanceReading>()
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.OrganizationId == organization, ct);
        var current = reading?.AccountRevision == revision ? reading : null;
        var now = clock.GetUtcNow();
        var expiresAt = reading?.InFlightUntil;
        var inFlight = expiresAt > now ? expiresAt : null;
        var cooldown = current?.CheckedAt + MinimumInterval;
        var next = cooldown > now && (inFlight is null || cooldown > inFlight) ? cooldown : inFlight;
        return View(current?.Credits, current?.ReadAt, current?.CheckedAt, current?.LastError) with
        {
            RefreshInProgress = inFlight is not null,
            NextRefreshAt = next,
        };
    }

    internal static SmsBalanceView View(
        int? credits,
        DateTimeOffset? readAt,
        DateTimeOffset? checkedAt,
        string? failure
    )
    {
        return (failure, credits) switch
        {
            (not null, _) => new SmsBalanceView(
                credits,
                readAt,
                checkedAt,
                "falhou",
                "Não foi possível atualizar o saldo de SMS. Tente novamente dentro de instantes."
            ),
            (_, null) => new SmsBalanceView(
                null,
                readAt,
                checkedAt,
                "desconhecido",
                "Ainda não foi possível ler o saldo de SMS na uSendit."
            ),
            _ => new SmsBalanceView(credits, readAt, checkedAt, "ok", null),
        };
    }
}
