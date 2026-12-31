using GabineteFlow.Admin.Core.Hosting;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Communications;
using GabineteFlow.Infrastructure.Integrations;
using GabineteFlow.Infrastructure.Repositories;
using GabineteFlow.Infrastructure.Services;
using GabineteFlow.Invoicing;
using GabineteFlow.Scheduling.Abstractions;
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
        services.AddDbContext<ApplicationDbContext>(
            (sp, o) =>
            {
                o.UseNpgsql(connection);
                // Appointment changes queue their notifications in the same transaction (no-op while sending is off).
                o.UseCommunications(sp);
            }
        );
        // Ports of the communications module: same database and tenant scope as the rest of the clinic.
        services.AddScoped<ICommunicationsDatabase, CommunicationsDatabase>();
        services.AddScoped<ICommunicationHealthReader, CommunicationHealthReaderAdapter>();
        services.AddScoped<IPatientContactPreferencesPort, PatientContactPreferencesAdapter>();
        services.AddScoped<IInvoicingDatabase, InvoicingDatabase>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddHttpContextAccessor();
        services.TryAddScoped<ICallerContextAccessor, NullCallerContextAccessor>();
        services.AddScoped<ISmartSchedulingRepository, SmartSchedulingRepository>();
        services.AddScoped<IPublicWaitlistOfferRepository, PublicWaitlistOfferRepository>();
        services.AddScoped<IOrganizationEstablishmentService, OrganizationEstablishmentService>();
        services.AddScoped<ITeamMemberService, TeamMemberService>();
        services.AddScoped<ITeamAdministrationService, TeamAdministrationService>();
        services.AddScoped<DocumentTemplateService>();
        services.AddScoped<IDocumentTemplateService>(sp => sp.GetRequiredService<DocumentTemplateService>());
        services.AddScoped<ISigningRequestService, SigningRequestService>();
        services.AddScoped<IStaffPinService, StaffPinService>();
        services.AddScoped<ISigningSessionService, SigningSessionService>();
        services.AddScoped<IDocumentSigningService, DocumentSigningService>();
        services.AddScoped<IBilledTeamAgendaFilter, BilledTeamAgendaFilter>();
        services.AddScoped<IWorkspaceCatalogRepository, WorkspaceCatalogRepository>();
        services.AddScoped<IPatientRepository, PatientRepository>();
        services.AddScoped<IAppointmentRepository, AppointmentRepository>();
        services.AddScoped<
            IPublicAppointmentConfirmationRepository,
            PublicAppointmentConfirmationRepository
        >();
        services.AddScoped<ICashRegisterRepository, CashRegisterRepository>();
        services.AddScoped<IClinicalRecordsRepository, ClinicalRecordsRepository>();
        services.AddScoped<IReportsRepository, ReportsRepository>();
        services.AddScoped<IClinicRepository>(sp => new ClinicRepository(
            sp.GetRequiredService<IWorkspaceCatalogRepository>(),
            sp.GetRequiredService<IPatientRepository>(),
            sp.GetRequiredService<IAppointmentRepository>(),
            sp.GetRequiredService<ICashRegisterRepository>(),
            sp.GetRequiredService<IClinicalRecordsRepository>(),
            sp.GetRequiredService<IReportsRepository>()
        ));
        services.AddScoped<IXdCustomerLinkRepository, XdCustomerLinkRepository>();
        services.AddScoped<IEquipmentRepository, EquipmentRepository>();
        services.AddScoped<IDatabaseReadiness, DatabaseReadiness>();
        services.AddSingleton<IPersistenceFailureClassifier, PersistenceFailureClassifier>();
        services.AddScoped<ISalesRepository, SalesRepository>();
        services.AddScoped<ISessionPacksRepository, SessionPacksRepository>();
        services.AddScoped<IGiftVoucherRepository, GiftVoucherRepository>();
        services.AddScoped<IInstallationBranding, InstallationBranding>();
        services.AddScoped<IInstallationSupportContact, InstallationSupportContact>();
        services.AddScoped<ICashOpeningRepository, CashOpeningRepository>();
        services.AddScoped<IXdArticleImportRepository, XdArticleImportRepository>();
        services.AddScoped<ITeamAgendaReader, TeamAgendaReader>();
        services.AddScoped<AgendaAccessContext>();
        services.AddScoped<ISlotRepository, SlotRepository>();
        services.AddScoped<IAvailabilityRepository, AvailabilityRepository>();
        services.AddScoped<ITodayQueries, TodayQueries>();
        services.AddScoped<IAuthenticationService, AuthenticationService>();
        services.AddScoped<IOnlineBookingRepository, OnlineBookingRepository>();
        services.AddScoped<IOnlineBookingConfigurationRepository>(sp =>
            sp.GetRequiredService<IOnlineBookingRepository>()
        );
        services.AddScoped<IOnlineBookingPublicCatalogRepository>(sp =>
            sp.GetRequiredService<IOnlineBookingRepository>()
        );
        services.AddScoped<IOnlineBookingRequestsRepository>(sp =>
            sp.GetRequiredService<IOnlineBookingRepository>()
        );
        services.AddScoped<IOnlineBookingPortalRepository>(sp =>
            sp.GetRequiredService<IOnlineBookingRepository>()
        );
        services.AddScoped<IOnlineBookingPhotoRepository, OnlineBookingPhotoRepository>();
        services.AddScoped<IPublicNewsRepository, PublicNewsRepository>();
        services.AddScoped<IPatientPrivacyRepository, PatientPrivacyRepository>();
        services.AddScoped<ActiveStaffProfileResolver>();
        services.AddScoped<IActiveStaffProfileResolver>(sp =>
            sp.GetRequiredService<ActiveStaffProfileResolver>()
        );
        services.AddHttpClient();

        return services;
    }
}

/// <summary>The communications module works on the clinic's own DbContext, so its writes share the transaction.</summary>
internal sealed class CommunicationsDatabase(ApplicationDbContext context) : ICommunicationsDatabase
{
    public DbContext Context => context;
}

internal sealed class InvoicingDatabase(ApplicationDbContext context) : IInvoicingDatabase
{
    public DbContext Context => context;
}

internal sealed class NullCallerContextAccessor : ICallerContextAccessor
{
    public EstablishmentExecutionContext? CurrentTenant => null;
    public bool CanAuthorizeClinicalAccess => false;
}
