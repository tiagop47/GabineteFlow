namespace GabineteFlow.Admin.Core.Abstractions;

using Dtos;

public interface IDockerTelemetryService
{
    Task<VpsHostResourceMetricView> GetVpsHostAndDockerMetricsAsync(CancellationToken ct = default);
}
