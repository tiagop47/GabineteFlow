namespace GabineteFlow.Admin.Core.Persistence;

// Platform identities never reference an organization or operational user.
public sealed class PlatformAdministrator
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Username { get; set; } = "";
    public string NormalizedUsername { get; set; } = "";
    public string PasswordHash { get; set; } = "";

    public string SecurityStamp { get; set; } = Guid.NewGuid().ToString("N");

    public bool Active { get; set; } = true;
    public int AccessFailedCount { get; set; }
    public DateTimeOffset? LockoutEnd { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastLoginAt { get; set; }
}
