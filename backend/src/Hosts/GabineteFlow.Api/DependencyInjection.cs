using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Api.Establishments;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Hosting;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Integrations;
using GabineteFlow.Invoicing;

namespace GabineteFlow.Api;

public static partial class DependencyInjection
{
    public static WebApplicationBuilder AddApiDependencies(this WebApplicationBuilder builder)
    {
        builder.ConfigureForwardedHeaders();
        builder.ConfigureLogging();
        builder.Services.AddInfrastructureServices(builder.Configuration);
        builder.Services.AddScoped<ICallerContextAccessor, HttpCallerContextAccessor>();
        // Email, SMS and marketing: one module, same database (schema "communications"). Delivery stays off in
        // Communications:Delivery:Mode (Off by default) and only the provider of a ready channel is reachable over HTTP.
        builder.Services.AddCommunications(
            builder.Configuration,
            CommunicationsHost.Api,
            builder.Configuration.GetConnectionString("Clinic")!
        );
        builder.Services.AddInvoicing();
        builder.Services.AddScoped<IInvoicingLicensing, InvoicingLicensing>();
        builder.Services.AddScoped<ICommunicationsLicensing, CommunicationsLicensing>();
        builder.Services.AddScoped<IBirthdaySource, XdBirthdaySource>();
        builder.Services.AddIntegrationSecretProtection(builder.Configuration, builder.Environment);
        builder.AddInstallationDatabase();
        builder.Services.AddScoped<ISmsAccountSource, StoredSmsAccountSource>();
        builder.Services.AddSingleton<IEmailAccountSource, StoredEmailAccountSource>();
        builder.Services.AddSingleton<IResendWebhookSecrets, StoredEmailWebhookSecrets>();
        builder.Services.UseStoredSmsAccounts();
        builder.AddSecurityServices();
        builder.AddControllersAndSerialization();
        builder.AddApplicationServices();

        return builder;
    }
}

/// <summary>The module sends only for organizations that bought "Communications".</summary>
internal sealed class CommunicationsLicensing(IOrganizationModules modules) : ICommunicationsLicensing
{
    public Task<bool> IsLicensedAsync(Guid organizationId, CancellationToken ct)
    {
        return modules.HasModuleAsync(organizationId, "Communications", ct);
    }

    public Task<bool> IsChannelLicensedAsync(Guid organizationId, string channel, CancellationToken ct)
    {
        return channel switch
        {
            "sms" or "email" => IsLicensedAsync(organizationId, ct),
            _ => Task.FromResult(false),
        };
    }
}

internal sealed class InvoicingLicensing(IOrganizationModules modules) : IInvoicingLicensing
{
    public Task<bool> HasModuleAsync(Guid organizationId, string moduleCode, CancellationToken ct)
    {
        return modules.HasModuleAsync(organizationId, moduleCode, ct);
    }
}
