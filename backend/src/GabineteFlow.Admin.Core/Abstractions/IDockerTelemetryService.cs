namespace GabineteFlow.Admin.Core.Abstractions;

using GabineteFlow.Admin.Core.Dtos;

public interface IDockerTelemetryService
{
    Task<VpsHostResourceMetricView> GetVpsHostAndDockerMetricsAsync(CancellationToken ct = default);
}
