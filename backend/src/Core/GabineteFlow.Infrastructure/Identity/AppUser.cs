using Microsoft.AspNetCore.Identity;

namespace GabineteFlow.Infrastructure;

public sealed class AppUser : IdentityUser
{
    public Guid ClinicId { get; set; }
}
