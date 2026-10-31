using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Domain.Exceptions;

namespace GabineteFlow.Admin.Core.Services;

public static class InstallationCompany
{
    public static OrganizationView? Resolve(IReadOnlyList<OrganizationView> companies) =>
        companies.Count switch
        {
            0 => null,
            1 => companies[0],
            _ => throw new AdminConflictException(
                "Esta instalação contém mais de uma empresa. Separe os dados por instalação antes de continuar."
            ),
        };
}
