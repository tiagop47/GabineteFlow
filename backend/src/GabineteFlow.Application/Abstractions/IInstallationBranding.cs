namespace GabineteFlow.Application.Abstractions;

public interface IInstallationBranding
{
    /// <summary>The name shown before login, or null while no single company is configured.</summary>
    Task<string?> GetNameAsync(CancellationToken ct);
}
