namespace GabineteFlow.Admin.Domain.Entities;

public sealed class PlatformError
{
    private PlatformError() { }

    public PlatformError(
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
        string? traceId = null
    )
    {
        Id = Guid.NewGuid();
        CreatedAt = DateTimeOffset.UtcNow;
        Message = string.IsNullOrWhiteSpace(message) ? "Erro interno não especificado" : message.Trim();
        ExceptionType = string.IsNullOrWhiteSpace(exceptionType) ? "Exception" : exceptionType.Trim();
        StackTrace = stackTrace;
        Path = string.IsNullOrWhiteSpace(path) ? "/" : path.Trim();
        HttpMethod = string.IsNullOrWhiteSpace(httpMethod) ? "GET" : httpMethod.Trim().ToUpperInvariant();
        StatusCode = statusCode;
        OrganizationId = organizationId;
        UserId = userId;
        IpAddress = ipAddress;
        UserAgent = userAgent;
        TraceId = traceId;
        IsResolved = false;
    }

    public Guid Id { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public string Message { get; private set; } = "";
    public string ExceptionType { get; private set; } = "";
    public string? StackTrace { get; private set; }
    public string Path { get; private set; } = "/";
    public string HttpMethod { get; private set; } = "GET";
    public int StatusCode { get; private set; } = 500;
    public Guid? OrganizationId { get; private set; }
    public string? UserId { get; private set; }
    public string? IpAddress { get; private set; }
    public string? UserAgent { get; private set; }
    public string? TraceId { get; private set; }
    public bool IsResolved { get; private set; }
    public DateTimeOffset? ResolvedAt { get; private set; }
    public string? ResolvedBy { get; private set; }
    public string? ResolutionNotes { get; private set; }

    public void MarkAsResolved(string resolvedBy, string? notes = null)
    {
        IsResolved = true;
        ResolvedAt = DateTimeOffset.UtcNow;
        ResolvedBy = resolvedBy;
        ResolutionNotes = notes;
    }

    public void Reopen()
    {
        IsResolved = false;
        ResolvedAt = null;
        ResolvedBy = null;
    }
}
