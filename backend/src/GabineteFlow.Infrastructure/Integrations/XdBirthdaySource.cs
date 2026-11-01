using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Infrastructure.Integrations;

public sealed class XdBirthdaySource(
    IServiceScopeFactory scopes,
    ILoggerFactory logs,
    IOrganizationModules modules,
    ApplicationDbContext database
) : IBirthdaySource
{
    public async Task<BirthdaySourceSnapshot> ReadAsync(
        Guid clinicId,
        IReadOnlyCollection<string> customerKeys,
        CancellationToken ct
    )
    {
        var organization = await database
            .ClinicOrganizations.Where(x => x.ClinicId == clinicId)
            .Select(x => x.OrganizationId)
            .SingleAsync(ct);
        if (!await modules.HasModuleAsync(organization, "XdSync", ct))
            throw new XdNotConfiguredException();
        var xd = new EstablishmentXdService(
            new ClinicContext(clinicId, "birthday-dispatcher"),
            scopes,
            logs,
            logs.CreateLogger<EstablishmentXdService>()
        );
        var dates = await xd.GetCustomerBirthdaysAsync(customerKeys, ct);
        return new(
            xd.ConnectionId,
            dates.Select(x => new CustomerBirthday(x.CustomerKey, x.BirthDate)).ToArray()
        );
    }
}
