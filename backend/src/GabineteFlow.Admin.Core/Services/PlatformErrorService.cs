using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Admin.Core.Services;

public sealed class PlatformErrorService : IPlatformErrorService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<PlatformErrorService> _logger;

    public PlatformErrorService(IServiceScopeFactory scopeFactory, ILogger<PlatformErrorService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    public async Task RecordErrorAsync(
        string message,
        string exceptionType,
        string? stackTrace,
        string path,
        string httpMethod,
        int statusCode = 500,
        Guid? organizationId = null,
        string? userId = null,
        string? ipAddress = null,
        string? userAgent = null,
        string? traceId = null,
        CancellationToken ct = default
    )
    {
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AdminDbContext>();

            var cleanMessage = Safety.PlatformErrorSanitizer.SanitizeText(message);
            var cleanStackTrace = stackTrace is not null
                ? Safety.PlatformErrorSanitizer.SanitizeText(stackTrace)
                : null;
            var cleanPath = Safety.PlatformErrorSanitizer.SanitizePath(path);
            var cleanUserId = userId is not null ? Safety.PlatformErrorSanitizer.SanitizeText(userId) : null;

            var error = new PlatformError(
                message: cleanMessage.Length > 2000 ? cleanMessage[..2000] : cleanMessage,
                exceptionType: exceptionType.Length > 200 ? exceptionType[..200] : exceptionType,
                stackTrace: cleanStackTrace,
                path: cleanPath.Length > 500 ? cleanPath[..500] : cleanPath,
                httpMethod: httpMethod.Length > 16 ? httpMethod[..16] : httpMethod,
                statusCode: statusCode,
                organizationId: organizationId,
                userId: cleanUserId?.Length > 100 ? cleanUserId[..100] : cleanUserId,
                ipAddress: ipAddress?.Length > 50 ? ipAddress[..50] : ipAddress,
                userAgent: userAgent?.Length > 500 ? userAgent[..500] : userAgent,
                traceId: traceId?.Length > 100 ? traceId[..100] : traceId
            );

            db.PlatformErrors.Add(error);
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex)
        {
            // Fail-safe: recording platform error must never throw or break the calling pipeline
            var safeOriginalMessage = Safety.PlatformErrorSanitizer.SanitizeText(message);
            _logger.LogError(
                ex,
                "Falha ao registar PlatformError na base de dados. Erro original: {OriginalMessage}",
                safeOriginalMessage
            );
        }
    }

    public async Task<(IReadOnlyList<PlatformErrorListItemDto> Items, int TotalCount)> GetErrorsPagedAsync(
        bool? onlyUnresolved,
        string? search,
        int page,
        int pageSize,
        CancellationToken ct = default
    )
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AdminDbContext>();

        var query = db.PlatformErrors.AsNoTracking().AsQueryable();

        if (onlyUnresolved == true)
        {
            query = query.Where(x => !x.IsResolved);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            query = query.Where(x =>
                x.Message.ToLower().Contains(term)
                || x.ExceptionType.ToLower().Contains(term)
                || x.Path.ToLower().Contains(term)
                || (x.TraceId != null && x.TraceId.ToLower().Contains(term))
            );
        }

        var total = await query.CountAsync(ct);

        var pageIndex = Math.Max(1, page);
        var size = Math.Clamp(pageSize, 5, 100);

        var list = await query
            .OrderByDescending(x => x.CreatedAt)
            .Skip((pageIndex - 1) * size)
            .Take(size)
            .Select(x => new PlatformErrorListItemDto(
                x.Id,
                x.CreatedAt,
                x.Message,
                x.ExceptionType,
                x.Path,
                x.HttpMethod,
                x.StatusCode,
                x.OrganizationId,
                x.UserId,
                x.IpAddress,
                x.TraceId,
                x.IsResolved,
                x.ResolvedAt,
                x.ResolvedBy
            ))
            .ToListAsync(ct);

        return (list, total);
    }

    public async Task<PlatformErrorSummaryDto> GetSummaryAsync(CancellationToken ct = default)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AdminDbContext>();

        var since24h = DateTimeOffset.UtcNow.AddHours(-24);

        var totalCount = await db.PlatformErrors.CountAsync(ct);
        var unresolvedCount = await db.PlatformErrors.CountAsync(x => !x.IsResolved, ct);
        var last24hCount = await db.PlatformErrors.CountAsync(x => x.CreatedAt >= since24h, ct);
        var lastIncidentAt = await db
            .PlatformErrors.OrderByDescending(x => x.CreatedAt)
            .Select(x => (DateTimeOffset?)x.CreatedAt)
            .FirstOrDefaultAsync(ct);

        return new PlatformErrorSummaryDto(
            TotalCount: totalCount,
            UnresolvedCount: unresolvedCount,
            Last24HoursCount: last24hCount,
            LastIncidentAt: lastIncidentAt
        );
    }

    public async Task<PlatformErrorDetailsDto?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AdminDbContext>();

        var x = await db.PlatformErrors.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id, ct);
        if (x is null)
            return null;

        return new PlatformErrorDetailsDto(
            x.Id,
            x.CreatedAt,
            x.Message,
            x.ExceptionType,
            x.StackTrace,
            x.Path,
            x.HttpMethod,
            x.StatusCode,
            x.OrganizationId,
            x.UserId,
            x.IpAddress,
            x.UserAgent,
            x.TraceId,
            x.IsResolved,
            x.ResolvedAt,
            x.ResolvedBy,
            x.ResolutionNotes
        );
    }

    public async Task<bool> MarkResolvedAsync(
        Guid id,
        string resolvedBy,
        string? notes = null,
        CancellationToken ct = default
    )
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AdminDbContext>();

        var error = await db.PlatformErrors.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (error is null)
            return false;

        error.MarkAsResolved(resolvedBy, notes);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> ReopenAsync(Guid id, CancellationToken ct = default)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AdminDbContext>();

        var error = await db.PlatformErrors.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (error is null)
            return false;

        error.Reopen();
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<int> MarkAllResolvedAsync(string resolvedBy, CancellationToken ct = default)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AdminDbContext>();

        var unresolved = await db.PlatformErrors.Where(x => !x.IsResolved).ToListAsync(ct);
        foreach (var item in unresolved)
        {
            item.MarkAsResolved(resolvedBy, "Resolução em lote");
        }
        await db.SaveChangesAsync(ct);
        return unresolved.Count;
    }

    public async Task<int> ClearResolvedAsync(CancellationToken ct = default)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AdminDbContext>();

        var resolved = await db.PlatformErrors.Where(x => x.IsResolved).ToListAsync(ct);
        db.PlatformErrors.RemoveRange(resolved);
        await db.SaveChangesAsync(ct);
        return resolved.Count;
    }
}
