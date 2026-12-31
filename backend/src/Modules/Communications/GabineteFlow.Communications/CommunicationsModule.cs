using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace GabineteFlow.Communications;

/// <summary>Composition of the communications module (email, SMS, marketing). Hosts touch only this class:
/// <list type="bullet">
/// <item><see cref="AddCommunications"/> — services of the module;</item>
/// <item><see cref="ApplyCommunications"/> — its tables (schema <c>communications</c>) in the application model;</item>
/// <item><see cref="UseCommunications"/> — its SaveChanges hook, so appointment changes queue notifications in the same
/// transaction.</item>
/// </list>
/// The host provides <see cref="ICommunicationsDatabase"/> and
/// <see cref="ICommunicationsLicensing"/>.</summary>
public static class CommunicationsModule
{
    public static bool HasPendingCommunicationWrites(this DbContext db)
    {
        return db.ChangeTracker.Entries<OutboxMessage>().Any(x => x.State == EntityState.Added)
            || db.ChangeTracker.Entries<Appointment>()
                .Any(x => x.State is EntityState.Added or EntityState.Modified);
    }

    /// <summary>Keep the planning interceptor and its patient locks inside the save's transaction.</summary>
    public static async Task<int> SaveWithMessagePrivacyAsync(
        this DbContext db,
        Func<Task<int>> save,
        CancellationToken ct
    )
    {
        await using var transaction =
            db.Database.CurrentTransaction is null && db.HasPendingCommunicationWrites()
                ? await db.Database.BeginTransactionAsync(ct)
                : null;
        var result = await save();
        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        return result;
    }

    /// <summary>PostgreSQL transaction lock shared by message insertion and patient erasure.</summary>
    public static Task LockPatientMessagesAsync(
        this DbContext db,
        Guid organizationId,
        Guid patientId,
        CancellationToken ct
    )
    {
        return db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({$"message-privacy:{organizationId:N}:{patientId:N}"}, 0))",
            ct
        );
    }

    /// <summary>PostgreSQL transaction lock serializing appointment notification planning and reminder recovery.</summary>
    internal static Task LockAppointmentNotificationsAsync(
        this DbContext db,
        Guid appointmentId,
        CancellationToken ct
    )
    {
        return db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({$"appointment-notify:{appointmentId:N}"}, 0))",
            ct
        );
    }

    /// <summary>Uses only the Admin account for each organization, with no global credential fallback.</summary>
    public static IServiceCollection UseStoredSmsAccounts(this IServiceCollection services)
    {
        services.AddSingleton<StoredSmsAccounts>();
        services.AddHostedService(sp => sp.GetRequiredService<OutboxProcessor>());
        return services;
    }

    /// <summary>Single-clinic installation: the clinic owns the account configured in the host (USendit:*) and
    /// its provider balance is the authority. There is no Admin organization to hold a wallet.</summary>
    public static IServiceCollection UseSingleSmsAccount(this IServiceCollection services)
    {
        services.AddSingleton<SingleSmsAccount>();
        return services;
    }

    internal const string LedgerConnection = "communications-ledger";

    /// <summary>Offline preflight: checks names and configuration only, without contacting a provider.</summary>
    public static int CheckDeliveryConfiguration(
        IConfiguration configuration,
        TextWriter output,
        string? channel = null
    )
    {
        var delivery = new DeliveryConfiguration(configuration);
        output.WriteLine($"Modo de envio: {delivery.Mode}");
        var channels = new[] { delivery.Sms, delivery.Email }
            .Where(x => channel is null || x.Channel == channel)
            .ToArray();
        if (channels.Any(x => x.Channel == "sms"))
        {
            output.WriteLine(
                "SMS: este diagnóstico verifica apenas a configuração local do processo. Para verificar a conta uSendit da empresa, use Admin → Integrações."
            );
        }

        foreach (var item in channels)
        {
            output.WriteLine($"{item.Channel}: {(item.Ready ? "configurado" : "bloqueado")}");
            foreach (var missing in item.Missing)
            {
                output.WriteLine($"  - {missing}");
            }
        }

        output.WriteLine(
            "Não verifica credenciais, DNS, saldo, licenças, modelos ou permissões dos pacientes. Não envia mensagens."
        );
        return channels.Any(x => x.Ready) ? 0 : 2;
    }

    public static IServiceCollection AddCommunications(
        this IServiceCollection services,
        IConfiguration configuration,
        CommunicationsHost host,
        string connectionString
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        services.TryAddSingleton(TimeProvider.System);
        // Every HTTP client of the host refuses before reaching a provider, except the provider of a ready channel.
        services.AddSingleton(sp => new SmsAccountConfiguration(
            configuration,
            sp.GetService<StoredSmsAccounts>() is not null,
            sp.GetService<SingleSmsAccount>() is not null
        ));
        services.AddSingleton(sp => new DeliveryConfiguration(
            sp.GetRequiredService<SmsAccountConfiguration>()
        ));
        services.AddExternalHttpSafety();
        // Bounded provider calls: a hung request ends as Unknown (reconciled, never resent) instead of holding the
        // batch for the default 100 s. No retry handler may ever be added here: a resend would be charged twice.
        services
            .AddHttpClient(UsenditSmsGateway.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(CreateProviderPrimaryHandler);
        // Resend SDK client on the same guarded pipeline: the safety filter applies to every named client.
        // Redirects stay disabled: a 307/308 would replay the email POST (with the patient's link) to a
        // destination the safety filter never checked.
        services
            .AddHttpClient(ResendEmailGateway.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(CreateProviderPrimaryHandler);
        // Communications:Delivery:Mode and per-channel readiness decide every real delivery (Off by default).
        services.TryAddSingleton<IDeliveryGate>(sp => sp.GetRequiredService<DeliveryConfiguration>());

        // Platform ledgers (credits, recipient reservations): own connections, autocommit, row locks.
        services.AddKeyedSingleton(LedgerConnection, (_, _) => NpgsqlDataSource.Create(connectionString));
        services.AddSingleton(sp => new SmsCreditService(
            sp.GetRequiredKeyedService<NpgsqlDataSource>(LedgerConnection),
            sp.GetRequiredService<TimeProvider>()
        ));
        services.AddSingleton<ISmsCredits>(sp => sp.GetRequiredService<SmsCreditService>());
        services.AddSingleton<ISmsCreditAdministration>(sp => sp.GetRequiredService<SmsCreditService>());
        if (host == CommunicationsHost.Admin)
        {
            return services;
        }

        // Bound graceful shutdown above the 30 s provider HTTP timeout so in-flight sends can finish and persist.
        services.Configure<Microsoft.Extensions.Hosting.HostOptions>(options =>
        {
            if (options.ShutdownTimeout < TimeSpan.FromSeconds(35))
            {
                options.ShutdownTimeout = TimeSpan.FromSeconds(35);
            }
        });

        services.AddScoped<ICommunicationsService, CommunicationsService>();
        services.AddSingleton<IResendDeliveryReports>(sp => new ResendDeliveryReports(
            sp.GetRequiredKeyedService<NpgsqlDataSource>(LedgerConnection),
            configuration,
            sp.GetRequiredService<TimeProvider>(),
            sp.GetService<IResendWebhookSecrets>()
        ));
        services.AddScoped<IMessageTemplateService, TemplatesService>();
        services.AddScoped<ICommunicationSettingsService, SettingsService>();
        services.AddScoped<IRecipientPreferencesService, PreferencesService>();
        services.AddScoped<ICommunicationPrivacyService, CommunicationPrivacyService>();
        services.AddSingleton<IRecipientCooldown>(sp => new RecipientGuard(
            sp.GetRequiredKeyedService<NpgsqlDataSource>(LedgerConnection),
            configuration
        ));
        services.AddSingleton<ISendSafeguards>(sp => new SendSafeguards(
            sp.GetRequiredKeyedService<NpgsqlDataSource>(LedgerConnection),
            sp.GetRequiredService<SmsAccountConfiguration>(),
            sp.GetRequiredService<TimeProvider>()
        ));
        services.AddSingleton<ISmsGateway>(sp => new UsenditSmsGateway(
            sp.GetRequiredService<IHttpClientFactory>(),
            sp.GetRequiredService<SmsAccountConfiguration>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<UsenditSmsGateway>>()
        ));
        services.AddSingleton<IEmailGateway>(sp => new ResendEmailGateway(
            sp.GetRequiredService<IHttpClientFactory>(),
            configuration,
            sp.GetService<IEmailAccountSource>(),
            sp.GetService<Microsoft.Extensions.Logging.ILogger<ResendEmailGateway>>()
        ));
        services.AddSingleton<IWaitlistOfferEmailDelivery>(sp => new WaitlistOfferEmailDelivery(
            sp.GetRequiredService<IDeliveryGate>(),
            sp.GetRequiredService<ISendSafeguards>(),
            sp.GetRequiredService<IEmailGateway>(),
            configuration,
            sp.GetService<SmsAccountConfiguration>(),
            sp.GetService<IEmailAccountSource>(),
            sp.GetService<Microsoft.Extensions.Logging.ILogger<WaitlistOfferEmailDelivery>>(),
            // ICommunicationsLicensing is scoped and resolved inside the delivery scope.
            licensing: null,
            scopeFactory: sp.GetRequiredService<IServiceScopeFactory>()
        ));
        services.AddSingleton<IPatientPortalLinkDelivery>(sp => new PatientPortalLinkDelivery(
            sp.GetRequiredService<IDeliveryGate>(),
            new SendSafeguards(
                sp.GetRequiredKeyedService<NpgsqlDataSource>(LedgerConnection),
                sp.GetRequiredService<SmsAccountConfiguration>(),
                sp.GetRequiredService<TimeProvider>(),
                usePortalEmailBudget: true
            ),
            sp.GetRequiredService<IEmailGateway>(),
            configuration,
            sp.GetService<SmsAccountConfiguration>(),
            sp.GetService<IEmailAccountSource>(),
            sp.GetService<Microsoft.Extensions.Logging.ILogger<PatientPortalLinkDelivery>>()
        ));
        services.AddScoped<AppointmentNotificationOutcome>();
        services.AddScoped<AppointmentNotificationInterceptor>();
        services.AddSingleton(sp => new OutboxProcessor(
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<IDeliveryGate>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<SmsAccountConfiguration>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<OutboxProcessor>>(),
            sp.GetRequiredService<SmsBalanceMonitor>()
        ));
        // The dispatcher runs only when delivery was deliberately configured (Sandbox or Live); it still checks each
        // channel's readiness before every message.
        if (DeliveryConfiguration.ReadMode(configuration) != DeliveryMode.Off)
        {
            services.AddHostedService(sp => sp.GetRequiredService<OutboxProcessor>());
        }

        services.AddSingleton<ReminderRecovery>();
        services.AddHostedService(sp => sp.GetRequiredService<ReminderRecovery>());
        services.AddSingleton<SmsBalanceRefresh>();
        services.AddSingleton<SmsBalanceMonitor>();
        services.AddHostedService(sp => sp.GetRequiredService<SmsBalanceMonitor>());
        services.AddSingleton<BirthdayDispatcher>();
        services.AddHostedService(sp => sp.GetRequiredService<BirthdayDispatcher>());
        services.AddSingleton<OutboxRetention>();
        services.AddHostedService(sp => sp.GetRequiredService<OutboxRetention>());
        return services;
    }

    /// <summary>A 307/308 cannot replay a provider POST to a destination the safety filter never checked.</summary>
    internal static HttpMessageHandler CreateProviderPrimaryHandler()
    {
        return new SocketsHttpHandler { AllowAutoRedirect = false };
    }

    /// <summary>Adds the module's tables to the application model.</summary>
    public static ModelBuilder ApplyCommunications(this ModelBuilder model)
    {
        model.ApplyConfiguration(new MessageTemplateConfiguration());
        model.ApplyConfiguration(new CommunicationSettingsConfiguration());
        model.ApplyConfiguration(new OutboxMessageConfiguration());
        model.ApplyConfiguration(new CommunicationPreferencesConfiguration());
        model.ApplyConfiguration(new SmsWalletConfiguration());
        model.ApplyConfiguration(new SmsLedgerEntryConfiguration());
        model.ApplyConfiguration(new CommunicationReservationConfiguration());
        model.ApplyConfiguration(new SendQuotaConfiguration());
        model.ApplyConfiguration(new SendQuotaUsageConfiguration());
        model.ApplyConfiguration(new ProviderHealthConfiguration());
        model.ApplyConfiguration(new SmsBalanceReadingConfiguration());
        model.Entity<WebhookReceipt>(builder =>
        {
            builder.ToTable("webhook_receipts", CommunicationsSchema.Name);
            builder.HasKey(x => x.TokenHash);
            builder.Property(x => x.TokenHash).HasMaxLength(64);
            builder.Property(x => x.PayloadHash).HasMaxLength(64);
            builder.HasIndex(x => x.ReceivedAt);
        });
        return model;
    }

    /// <summary>Registers the appointment notification hook when the module is composed in this host.</summary>
    public static DbContextOptionsBuilder UseCommunications(
        this DbContextOptionsBuilder options,
        IServiceProvider services
    )
    {
        if (services.GetService<AppointmentNotificationInterceptor>() is { } interceptor)
        {
            options.AddInterceptors(interceptor);
        }

        return options;
    }
}
