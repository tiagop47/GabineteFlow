using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Domain.Exceptions;

namespace GabineteFlow.Admin.Core.Services;

public static class InstallationCompany
{
    public static OrganizationView? Resolve(IReadOnlyList<OrganizationView> companies)
    {
        return SingleCompany(companies);
    }

    public static AuthorizationOrganization? ResolveAuthorization(
        IReadOnlyList<AuthorizationOrganization> companies
    )
    {
        return SingleCompany(companies);
    }

    private static T? SingleCompany<T>(IReadOnlyList<T> companies)
        where T : class
    {
        return companies.Count switch
        {
            0 => null,
            1 => companies[0],
            _ => throw new AdminConflictException(
                "Esta instalação contém mais de uma empresa. Separe os dados por instalação antes de continuar."
            ),
        };
    }
}
