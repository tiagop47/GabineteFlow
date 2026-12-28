using Microsoft.AspNetCore.Identity;

namespace GabineteFlow.Infrastructure;

public sealed class AppUser : IdentityUser, GabineteFlow.Domain.Entities.INonDeletableEntity
{
    public Guid ClinicId { get; set; }
}
