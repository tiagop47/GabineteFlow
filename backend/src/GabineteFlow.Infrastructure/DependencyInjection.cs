using GabineteFlow.Application.Abstractions;
using GabineteFlow.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace GabineteFlow.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructureServices(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        var connection =
            configuration.GetConnectionString("Clinic")
            ?? throw new InvalidOperationException(
                "Configure ConnectionStrings__Clinic (PostgreSQL próprio)."
            );
        services.AddDbContext<ApplicationDbContext>(o =>
        {
            o.UseNpgsql(connection);
        });
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<IClinicRepository, ClinicRepository>();
        services.AddScoped<GabineteFlow.Scheduling.Abstractions.AgendaAccessContext>();
        services.AddScoped<GabineteFlow.Scheduling.Abstractions.ISlotRepository, SlotRepository>();
        services.AddScoped<
            GabineteFlow.Scheduling.Abstractions.IAvailabilityRepository,
            AvailabilityRepository
        >();
        services.Configure<XdOptions>(configuration.GetSection("Xd"));
        services.AddScoped<IXdIntegrationService, XdReadAdapter>();
        services.AddScoped<IAuthenticationService, AuthenticationService>();
        services.AddScoped<ICommunicationsRepository, CommunicationsRepository>();
        services.AddScoped<IAccountRecoveryService, Services.AccountRecoveryService>();
        services.AddScoped<ActiveStaffProfileResolver>();
        return services;
    }
}
