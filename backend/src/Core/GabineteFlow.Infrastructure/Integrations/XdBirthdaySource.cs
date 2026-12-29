using System.Data.Common;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Exceptions;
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
        await RequireXdModuleAsync(clinicId, ct);
        var xd = new EstablishmentXdService(
            new ClinicContext(clinicId, "birthday-dispatcher"),
            scopes,
            logs,
            logs.CreateLogger<EstablishmentXdService>()
        );
        var dates = await xd.GetCustomerBirthdaysAsync(customerKeys, ct);
        return new BirthdaySourceSnapshot(
            xd.ConnectionId,
            dates.Select(x => new CustomerBirthday(x.CustomerKey, x.BirthDate, x.CustomerId)).ToArray()
        );
    }

    private async Task RequireXdModuleAsync(Guid clinicId, CancellationToken ct)
    {
        try
        {
            var organization = await database
                .ClinicOrganizations.Where(x => x.ClinicId == clinicId)
                .Select(x => x.OrganizationId)
                .SingleAsync(ct);
            if (!await modules.HasModuleAsync(organization, "XdSync", ct))
            {
                throw new XdNotConfiguredException();
            }
        }
        catch (Exception ex)
            when (ex is DbException or TimeoutException
                || ex.InnerException is DbException or TimeoutException
            )
        {
            ct.ThrowIfCancellationRequested();
            logs.CreateLogger<XdBirthdaySource>()
                .LogWarning(
                    "Falha ao ler a licença XD para aniversários do gabinete {ClinicId}: {ErrorType}",
                    clinicId,
                    ex.GetType().Name
                );
            throw new XdUnavailableException();
        }
    }
}
