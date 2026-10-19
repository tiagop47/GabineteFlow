namespace GabineteFlow.Admin.Core.Abstractions;

public sealed record PlatformErrorSummaryDto(
    int TotalCount,
    int UnresolvedCount,
    int Last24HoursCount,
    DateTimeOffset? LastIncidentAt
);

public sealed record PlatformErrorListItemDto(
    Guid Id,
    DateTimeOffset CreatedAt,
    string Message,
    string ExceptionType,
    string Path,
    string HttpMethod,
    int StatusCode,
    Guid? OrganizationId,
    string? UserId,
    string? IpAddress,
    string? TraceId,
    bool IsResolved,
    DateTimeOffset? ResolvedAt,
    string? ResolvedBy
);

public sealed record PlatformErrorDetailsDto(
    Guid Id,
    DateTimeOffset CreatedAt,
    string Message,
    string ExceptionType,
    string? StackTrace,
    string Path,
    string HttpMethod,
    int StatusCode,
    Guid? OrganizationId,
    string? UserId,
    string? IpAddress,
    string? UserAgent,
    string? TraceId,
    bool IsResolved,
    DateTimeOffset? ResolvedAt,
    string? ResolvedBy,
    string? ResolutionNotes
);

public interface IPlatformErrorService
{
    Task RecordErrorAsync(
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
    );

    Task<(IReadOnlyList<PlatformErrorListItemDto> Items, int TotalCount)> GetErrorsPagedAsync(
        bool? onlyUnresolved,
        string? search,
        int page,
        int pageSize,
        CancellationToken ct = default
    );

    Task<PlatformErrorSummaryDto> GetSummaryAsync(CancellationToken ct = default);

    Task<PlatformErrorDetailsDto?> GetByIdAsync(Guid id, CancellationToken ct = default);

    Task<bool> MarkResolvedAsync(
        Guid id,
        string resolvedBy,
        string? notes = null,
        CancellationToken ct = default
    );

    Task<bool> ReopenAsync(Guid id, CancellationToken ct = default);

    Task<int> MarkAllResolvedAsync(string resolvedBy, CancellationToken ct = default);

    Task<int> ClearResolvedAsync(CancellationToken ct = default);
}
