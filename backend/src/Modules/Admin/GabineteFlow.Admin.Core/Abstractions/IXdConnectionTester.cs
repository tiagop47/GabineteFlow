using GabineteFlow.Admin.Core.Dtos;

namespace GabineteFlow.Admin.Core.Abstractions;

/// <summary>Port for testing live connectivity to an external XD MariaDB/MySQL server (DIP).</summary>
public interface IXdConnectionTester
{
    Task<TestIntegrationResult> TestConnectionAsync(
        ConfigureXdIntegrationRequest request,
        CancellationToken ct
    );
}
