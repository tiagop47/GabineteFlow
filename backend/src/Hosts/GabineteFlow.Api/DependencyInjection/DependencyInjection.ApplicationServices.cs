using System.Security.Claims;
using GabineteFlow.Api.Establishments;
using GabineteFlow.Api.PatientPortal;
using GabineteFlow.Api.Public;
using GabineteFlow.Api.Signing;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Communications;
using GabineteFlow.Infrastructure.Security;
using GabineteFlow.Infrastructure.Services;
using GabineteFlow.Scheduling.Abstractions;
using GabineteFlow.Scheduling.Services;
using Microsoft.AspNetCore.DataProtection;

namespace GabineteFlow.Api;

public static partial class DependencyInjection
{
    public static void AddApplicationServices(this WebApplicationBuilder builder)
    {
        builder.Services.AddScoped(sp => new CashRegisterApplicationService(
            sp.GetRequiredService<ICashRegisterRepository>(),
            sp.GetRequiredService<IWorkspaceCatalogRepository>(),
            sp.GetRequiredService<IReportsRepository>(),
            sp.GetRequiredService<IXdIntegrationService>(),
            sp.GetRequiredService<TimeProvider>()
        ));
        builder.Services.AddScoped(sp => new ClinicalRecordsApplicationService(
            sp.GetRequiredService<IClinicalRecordsRepository>(),
            sp.GetRequiredService<IAppointmentRepository>(),
            sp.GetRequiredService<IPatientRepository>(),
            sp.GetRequiredService<TimeProvider>()
        ));
        builder.Services.AddSingleton<IXdSyncPlanKeyProvider>(sp => new PersistedXdSyncPlanKeyProvider(
            sp.GetRequiredService<IDataProtectionProvider>(),
            sp.GetRequiredService<IConfiguration>(),
            Path.Combine(builder.Environment.ContentRootPath, "keys")
        ));
        builder.Services.AddScoped<IAppointmentApplication, AppointmentApplication>();
        builder.Services.AddSingleton(sp =>
            AppointmentConfirmationConfiguration.Load(
                sp.GetRequiredService<IConfiguration>(),
                sp.GetRequiredService<IDataProtectionProvider>(),
                Path.Combine(builder.Environment.ContentRootPath, "keys")
            )
        );
        builder.Services.AddScoped<
            IPublicAppointmentConfirmationService,
            PublicAppointmentConfirmationService
        >();
        builder.Services.AddScoped<XdCustomerSyncApplicationService>();
        builder.Services.AddScoped<ClinicCatalogApplicationService>();
        builder.Services.AddScoped<ClinicApplication>(sp => new ClinicApplication(
            sp.GetRequiredService<IWorkspaceCatalogRepository>(),
            sp.GetRequiredService<IPatientRepository>(),
            sp.GetRequiredService<IAppointmentRepository>(),
            sp.GetRequiredService<ICashRegisterRepository>(),
            sp.GetRequiredService<IXdCustomerLinkRepository>(),
            sp.GetRequiredService<IXdIntegrationService>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetService<IOrganizationModules>(),
            sp.GetRequiredService<IAppointmentApplication>(),
            sp.GetRequiredService<CashRegisterApplicationService>(),
            sp.GetRequiredService<ClinicalRecordsApplicationService>(),
            sp.GetRequiredService<XdCustomerSyncApplicationService>(),
            sp.GetRequiredService<ClinicCatalogApplicationService>()
        ));
        builder.Services.AddScoped<IClinicApplicationService>(sp =>
            sp.GetRequiredService<ClinicApplication>()
        );
        builder.Services.AddScoped<IWorkspaceCatalogApplicationService>(sp =>
            sp.GetRequiredService<ClinicApplication>()
        );
        builder.Services.AddScoped<IPatientApplicationService>(sp =>
            sp.GetRequiredService<ClinicApplication>()
        );
        builder.Services.AddScoped<IXdCustomerApplicationService>(sp =>
            sp.GetRequiredService<ClinicApplication>()
        );
        builder.Services.AddScoped<IAppointmentApplicationService>(sp =>
            sp.GetRequiredService<ClinicApplication>()
        );
        builder.Services.AddScoped<ICashRegisterApplicationService>(sp =>
            sp.GetRequiredService<ClinicApplication>()
        );
        builder.Services.AddScoped<IClinicalRecordsApplicationService>(sp =>
            sp.GetRequiredService<ClinicApplication>()
        );
        builder.Services.AddScoped<IReportsApplicationService>(sp =>
            sp.GetRequiredService<ClinicApplication>()
        );
        builder.Services.AddScoped<EquipmentService>();
        builder.Services.AddScoped<EquipmentUtilizationService>();
        builder.Services.AddScoped<EquipmentBoardService>();
        builder.Services.AddScoped<OnlineBookingConfigurationService>();
        builder.Services.AddScoped<OnlineBookingRequestsService>();
        builder.Services.AddScoped<OnlineBookingPublicCatalogService>();
        builder.Services.AddScoped<OnlineBookingPortalRequestsService>();
        builder.Services.AddScoped<OnlineBookingService>();
        builder.Services.AddScoped<OnlineBookingPhotoService>();
        builder.Services.AddScoped<OnlineBookingCoverPhotoService>();
        builder.Services.AddScoped<PublicNewsService>();
        builder.Services.AddScoped<PublicBookingApplicationService>();
        builder.Services.AddScoped<PatientPortalPacksService>();
        builder.Services.AddScoped<PatientPortalEquipmentService>();
        builder.Services.AddScoped<PatientPortalMagicLinkService>();
        builder.Services.AddScoped<PublicPageMetadata>();
        builder.Services.AddSingleton<IPublicPageTemplate, WwwrootPublicPageTemplate>();
        builder.Services.AddMemoryCache(o =>
        {
            o.SizeLimit = 512;
            o.CompactionPercentage = 0.25;
        });
        builder.Services.AddSingleton<OnlineRequestExpiryService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<OnlineRequestExpiryService>());
        builder.Services.AddSingleton<XdCustomerImportService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<XdCustomerImportService>());
        builder.Services.AddScoped(sp => new PatientPrivacyService(
            sp.GetRequiredService<IPatientApplicationService>(),
            sp.GetRequiredService<IClinicalRecordsApplicationService>(),
            sp.GetRequiredService<IPatientPrivacyRepository>(),
            sp.GetRequiredService<IPatientContactPreferencesPort>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<AgendaAccessContext>(),
            sp.GetRequiredService<ISalesRepository>(),
            sp.GetRequiredService<ISessionPacksRepository>(),
            sp.GetService<ISigningRequestService>()
        ));
        builder.Services.AddScoped<SalesService>();
        builder.Services.AddScoped<SessionPacksApplicationService>();
        builder.Services.AddScoped<GiftVoucherService>();
        builder.Services.AddScoped<CashOpeningService>();
        builder.Services.AddScoped(sp => new TodayService(
            sp.GetRequiredService<IWorkspaceCatalogApplicationService>(),
            sp.GetRequiredService<IAppointmentApplicationService>(),
            sp.GetRequiredService<IXdCustomerApplicationService>(),
            sp.GetRequiredService<OnlineBookingService>(),
            sp.GetRequiredService<CashOpeningService>(),
            sp.GetRequiredService<ICommunicationHealthReader>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetService<ITodayQueries>()
        ));
        builder.Services.AddScoped<XdArticleImportService>();
        // Only the running API cleans technical rows; Infrastructure itself registers no background work.
        builder.Services.AddSingleton<DataRetentionService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<DataRetentionService>());
        builder.Services.AddScoped<ISmartSchedulingService, SmartSchedulingService>();
        builder.Services.AddScoped<IPublicWaitlistOfferService, PublicWaitlistOfferService>();
        builder.Services.AddScoped<IWaitlistOfferNotificationSender, WaitlistOfferNotificationSender>();
        builder.Services.AddScoped<IAvailabilityApplicationService, AvailabilityApplicationService>();
        builder.Services.AddScoped<ISlotApplicationService, SlotApplicationService>();
        builder.Services.AddScoped(sp =>
        {
            var http = sp.GetRequiredService<IHttpContextAccessor>().HttpContext;
            var principal = http?.User;
            var tenant = http?.Features.Get<EstablishmentExecutionContext>();
            return new ClinicContext(
                tenant?.EstablishmentId ?? Guid.Empty,
                principal?.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty
            );
        });
        builder.Services.AddHttpContextAccessor();
    }
}
