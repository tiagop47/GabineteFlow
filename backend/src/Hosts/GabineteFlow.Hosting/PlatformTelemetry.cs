using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace GabineteFlow.Hosting;

/// <summary>
///     OpenTelemetry-compatible tracing and metrics primitives built on .NET BCL
///     (<see cref="ActivitySource" /> and <see cref="Meter" />). Subscribe to source/meter name
///     <c>GabineteFlow*</c> in any OTLP exporter without coupling the codebase to a vendor SDK.
/// </summary>
public static class PlatformTelemetry
{
    public const string ServiceName = "GabineteFlow";

    public static readonly ActivitySource ActivitySource = new(ServiceName);
    public static readonly Meter Meter = new(ServiceName);

    public static readonly Counter<long> HttpErrors = Meter.CreateCounter<long>(
        "gabineteflow.http.errors",
        "{error}",
        "Count of unhandled HTTP request errors handled by the exception pipeline."
    );

    public static void RecordHttpError(int statusCode, string errorType, bool transient)
    {
        HttpErrors.Add(
            1,
            new KeyValuePair<string, object?>("http.response.status_code", statusCode),
            new KeyValuePair<string, object?>("error.type", errorType),
            new KeyValuePair<string, object?>("error.transient", transient)
        );
        if (Activity.Current is { } activity)
        {
            activity.SetTag("http.response.status_code", statusCode);
            activity.SetTag("error.type", errorType);
            if (statusCode >= 500)
            {
                activity.SetStatus(ActivityStatusCode.Error, errorType);
            }
        }
    }
}
