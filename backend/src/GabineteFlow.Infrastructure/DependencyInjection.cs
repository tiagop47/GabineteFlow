using GabineteFlow.Application.Abstractions;
using GabineteFlow.Communications;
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
        services.AddDbContext<ApplicationDbContext>((sp, o) =>
        {
            o.UseNpgsql(connection);
            // Appointment changes queue their notifications in the same transaction (no-op while sending is off).
            o.UseCommunications(sp);
        });
        // Ports of the communications module: same database and tenant scope as the rest of the clinic.
        services.AddScoped<ICommunicationsDatabase, CommunicationsDatabase>();
        services.AddScoped<ICommunicationsTenantScope>(sp => sp.GetRequiredService<Tenancy.TenantDataScope>());
        services.TryAddSingleton(TimeProvider.System);
        services.AddHttpContextAccessor();
        services.AddScoped<Tenancy.TenantDataScope>();
        services.AddScoped<IClinicRepository, ClinicRepository>();
        services.AddScoped<GabineteFlow.Scheduling.Abstractions.ITeamAgendaReader, TeamAgendaReader>();
        services.AddScoped<GabineteFlow.Scheduling.Abstractions.AgendaAccessContext>();
        services.AddScoped<GabineteFlow.Scheduling.Abstractions.ISlotRepository, SlotRepository>();
        services.AddScoped<
            GabineteFlow.Scheduling.Abstractions.IAvailabilityRepository,
            AvailabilityRepository
        >();
        services.Configure<XdOptions>(configuration.GetSection("Xd"));
        services.AddScoped<IXdIntegrationService, XdReadAdapter>();
        services.AddScoped<IAuthenticationService, AuthenticationService>();
        services.AddScoped<IOnlineBookingRepository, OnlineBookingRepository>();
        services.AddScoped<IPatientPrivacyRepository, PatientPrivacyRepository>();
        services.AddScoped<IAccountRecoveryService, Services.AccountRecoveryService>();
        services.AddScoped<ActiveStaffProfileResolver>();
        services.AddHttpClient();

        return services;
    }
}

/// <summary>The communications module works on the clinic's own DbContext, so its writes share the transaction.</summary>
internal sealed class CommunicationsDatabase(ApplicationDbContext context) : ICommunicationsDatabase
{
    public DbContext Context => context;
}
