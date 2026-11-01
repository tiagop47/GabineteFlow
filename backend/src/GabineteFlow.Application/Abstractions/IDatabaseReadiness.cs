namespace GabineteFlow.Application.Abstractions;

public interface IDatabaseReadiness
{
    Task<bool> CanConnectAsync(CancellationToken ct);
}
