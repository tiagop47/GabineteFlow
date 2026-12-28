namespace GabineteFlow.Hosting;

/// <summary>Host-neutral sink for sanitized diagnostic error records (implemented by Admin's platform error store).</summary>
public interface IRequestErrorRecorder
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
}
