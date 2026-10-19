using GabineteFlow.Application.Abstractions;
using GabineteFlow.Infrastructure.Communications;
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
            o.AddInterceptors(sp.GetRequiredService<AppointmentNotificationInterceptor>());
        });
        services.TryAddSingleton<GabineteFlow.Communications.IDeliveryGate, PolicyDeliveryGate>();
        services.AddScoped<AppointmentNotificationInterceptor>();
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
        services.AddScoped<ICommunicationsRepository, CommunicationsRepository>();
        services.AddScoped<IOnlineBookingRepository, OnlineBookingRepository>();
        services.AddScoped<IMessageTemplateRepository, MessageTemplateRepository>();
        services.AddScoped<ICommunicationSettingsRepository, CommunicationSettingsRepository>();
        services.AddScoped<IPatientPrivacyRepository, PatientPrivacyRepository>();
        services.AddScoped<IAccountRecoveryService, Services.AccountRecoveryService>();
        services.AddScoped<ActiveStaffProfileResolver>();

        // Comunicações & Transactional Outbox
        services.AddHttpClient();
        // Provider adapters of the communications module (every HTTP client is still blocked by
        // ExternalCommunicationSafety; delivery stays off in CommunicationDeliveryPolicy).
        services.AddSingleton<GabineteFlow.Communications.ISmsGateway, UsenditSmsGateway>();
        services.AddSingleton<GabineteFlow.Communications.IEmailGateway, MailgunEmailGateway>();
        // Delivery remains disabled; never start the draft dispatcher automatically.
        services.AddSingleton<OutboxProcessorService>();

        return services;
    }
}
