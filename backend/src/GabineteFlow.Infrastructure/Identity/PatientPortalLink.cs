namespace GabineteFlow.Infrastructure;

internal sealed class PatientPortalLink
{
    public Guid ClinicId { get; init; }
    public string ContactHash { get; init; } = "";
    public string? TokenHash { get; init; }
    public string? ProtectedEmail { get; init; }
    public DateTimeOffset ExpiresAt { get; init; }
    public DateTimeOffset ResendAt { get; init; }
}
