using GabineteFlow.Domain.Entities;
using Microsoft.AspNetCore.Identity;

namespace GabineteFlow.Infrastructure;

public sealed class AppUser : IdentityUser, INonDeletableEntity
{
    public Guid ClinicId { get; set; }
}
