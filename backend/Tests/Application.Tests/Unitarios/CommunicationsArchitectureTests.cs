using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using GabineteFlow.Communications;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GabineteFlow.Application.Tests.Unitarios;

// The communications module (email, SMS, marketing) is one bounded context: it depends only on the shared domain,
// exposes a small public surface and nothing about sending lives anywhere else.
public sealed class CommunicationsArchitectureTests
{
    private static readonly Assembly Module = typeof(CommunicationsModule).Assembly;

    // Change deliberately: every public type is a contract other modules may bind to.
    private static readonly string[] PublicSurface =
    [
        nameof(IBirthdaySource),
        // Lets the API report whether a cancel/reschedule notified the client (UX-AGENDA-1).
        nameof(AppointmentNotificationOutcome),
        nameof(PlannedNoticeOutcome),
        nameof(CustomerBirthday),
        nameof(BirthdaySourceSnapshot),
        nameof(DeliveryChannelStatus),
        nameof(EmailAccount),
        nameof(ExternalHttpSafety),
        nameof(CommunicationFailureCount),
        nameof(CommunicationLogDto),
        nameof(CommunicationsHealthDto),
        nameof(CommunicationSettingsView),
        nameof(CommunicationsHost),
        nameof(CommunicationsModule),
        nameof(CommunicationsPreviewContextDto),
        nameof(CommunicationsSummaryDto),
        nameof(SmsBalanceView),
        nameof(ICommunicationSettingsService),
        nameof(ICommunicationPrivacyService),
        nameof(ICommunicationsDatabase),
        nameof(ICommunicationsLicensing),
        nameof(ICommunicationsService),
        nameof(IEmailAccountSource),
        nameof(IExternalHttpAllowance),
        nameof(IMessageTemplateService),
        nameof(IResendDeliveryReports),
        nameof(IResendWebhookSecrets),
        nameof(ResendWebhookSecret),
        // The API quarantines restored SMS at startup before workers run (backup restore).
        nameof(RestoredSmsQuarantine),
        // The Admin refuses swapping the uSendit account while SMS are unresolved.
        nameof(SmsAccountChangeGuard),
        nameof(IPatientPortalLinkDelivery),
        nameof(IWaitlistOfferEmailDelivery),
        nameof(WaitlistOfferEmailRequest),
        nameof(IRecipientPreferencesService),
        nameof(ISmsAccountSource),
        nameof(ISmsCreditAdministration),
        nameof(MessageTemplateView),
        nameof(PatientCommunicationPreferences),
        nameof(SaveCommunicationSettings),
        nameof(SaveMessageTemplate),
        nameof(SmsLedgerKind),
        nameof(SmsLedgerView),
        nameof(SmsOperatorDisposition),
        nameof(SmsWalletView),
        nameof(UpdatePatientCommunicationPreferences),
    ];

    private static readonly Regex CommunicationsConcepts = new(
        "Usendit|Resend|Outbox|SmsCredit|SmsWallet|SmsLedger|MessageTemplate|CommunicationSettings|"
            + "CommunicationReservation|RecipientGuard|RecipientCooldown|DeliveryGate|CommunicationPreferences|"
            + "ExternalCommunicationSafety|ExternalHttpSafety|NotificationInterceptor",
        RegexOptions.IgnoreCase
    );

    private static IEnumerable<Assembly> ApplicationAssemblies()
    {
        return Directory
            .GetFiles(AppContext.BaseDirectory, "GabineteFlow.*.dll")
            .Select(path => Assembly.Load(AssemblyName.GetAssemblyName(path)))
            .Where(assembly => assembly != Module);
    }

    [Fact]
    public void Module_depends_only_on_the_shared_domain()
    {
        var references = Module
            .GetReferencedAssemblies()
            .Select(x => x.Name!)
            .Where(name => name.StartsWith("GabineteFlow", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(["GabineteFlow.Domain"], references);
    }

    [Fact]
    public void Public_surface_is_only_the_declared_contracts()
    {
        var exported = Module.GetExportedTypes().Select(x => x.Name).Order().ToArray();
        Assert.Equal(PublicSurface.Order().ToArray(), exported);
        Assert.All(
            Module.GetExportedTypes(),
            type => Assert.Equal("GabineteFlow.Communications", type.Namespace)
        );
    }

    [Fact]
    public void Internals_are_visible_only_to_test_assemblies()
    {
        var friends = Module.GetCustomAttributes<InternalsVisibleToAttribute>().Select(x => x.AssemblyName);
        Assert.All(
            friends,
            friend =>
                Assert.True(
                    friend.EndsWith(".Tests", StringComparison.Ordinal)
                        || friend == "DynamicProxyGenAssembly2",
                    friend
                )
        );
    }

    [Fact]
    public void No_other_assembly_implements_sending_templates_outbox_or_credits()
    {
        var leaks = ApplicationAssemblies()
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => !type.IsDefined(typeof(CompilerGeneratedAttribute), false))
            // Migration history keeps its names (TransactionalOutbox, MessageTemplates...): it only describes tables.
            .Where(type =>
                !typeof(Migration).IsAssignableFrom(type) && !typeof(ModelSnapshot).IsAssignableFrom(type)
            )
            // Admin portal configures integration credentials; it does not implement sending, templates, outbox or credits.
            .Where(type =>
                !type.Assembly.GetName().Name!.StartsWith("GabineteFlow.Admin", StringComparison.Ordinal)
            )
            .Where(type =>
                type.Namespace == "GabineteFlow.Communications" || CommunicationsConcepts.IsMatch(type.Name)
            )
            .Select(type => $"{type.Assembly.GetName().Name}: {type.FullName}")
            .ToArray();
        Assert.Empty(leaks);
    }
}
