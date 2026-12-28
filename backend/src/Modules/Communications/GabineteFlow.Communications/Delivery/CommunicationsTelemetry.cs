using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace GabineteFlow.Communications;

/// <summary>OpenTelemetry-compatible tracing and metrics for the communications outbox.</summary>
internal static class CommunicationsTelemetry
{
    public const string SourceName = "GabineteFlow.Communications";

    public static readonly ActivitySource ActivitySource = new(SourceName);
    public static readonly Meter Meter = new(SourceName);

    public static readonly Counter<long> DispatchAttempts = Meter.CreateCounter<long>(
        "gabineteflow.communications.outbox.dispatched",
        unit: "{message}",
        description: "Outbox dispatch attempts, including failed or uncertain provider outcomes."
    );
}
