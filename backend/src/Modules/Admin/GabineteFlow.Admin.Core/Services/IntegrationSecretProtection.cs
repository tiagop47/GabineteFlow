using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using GabineteFlow.Admin.Domain.Enums;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace GabineteFlow.Admin.Core.Services;

public sealed class IntegrationSecretProtection(IDataProtectionProvider provider)
{
    public const string Prefix = "gf:usendit:v1:";
    public const string XdPrefix = "gf:xd:v1:";
    public const string ResendPrefix = "gf:resend:v1:";

    public string Protect(
        Guid organizationId,
        string configuration,
        IntegrationProvider integrationProvider = IntegrationProvider.USendit
    )
    {
        if (organizationId == Guid.Empty)
        {
            throw new ArgumentException("Organização obrigatória.", nameof(organizationId));
        }

        return EnvelopePrefix(integrationProvider)
            + Protector(organizationId, integrationProvider).Protect(configuration);
    }

    public string? Read(
        Guid organizationId,
        string configuration,
        IntegrationProvider integrationProvider = IntegrationProvider.USendit
    )
    {
        var prefix = EnvelopePrefix(integrationProvider);
        if (!configuration.StartsWith(prefix, StringComparison.Ordinal))
        {
            return configuration.TrimStart().StartsWith('{') ? configuration : null;
        }

        try
        {
            return Protector(organizationId, integrationProvider).Unprotect(configuration[prefix.Length..]);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private static string EnvelopePrefix(IntegrationProvider integrationProvider)
    {
        return integrationProvider switch
        {
            IntegrationProvider.USendit => Prefix,
            IntegrationProvider.Xd => XdPrefix,
            IntegrationProvider.Resend => ResendPrefix,
            _ => throw new ArgumentOutOfRangeException(nameof(integrationProvider)),
        };
    }

    private IDataProtector Protector(Guid organizationId, IntegrationProvider integrationProvider)
    {
        return provider.CreateProtector(
            "IntegrationConfiguration",
            integrationProvider.ToString(),
            "v1",
            organizationId.ToString("N")
        );
    }
}

public static class IntegrationSecretRegistration
{
    public static IServiceCollection AddIntegrationSecretProtection(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment
    )
    {
        services.AddSingleton(_ => Create(configuration, environment));
        return services;
    }

    public static IntegrationSecretProtection Create(
        IConfiguration configuration,
        IHostEnvironment environment
    )
    {
        var path = configuration["IntegrationSecrets:Path"];
        if (string.IsNullOrWhiteSpace(path))
        {
            var keyRoot = configuration["DataProtection:Path"];
            if (!string.IsNullOrWhiteSpace(keyRoot))
            {
                path = Path.Combine(keyRoot, "integrations");
            }
            else if (environment.IsDevelopment())
            {
                var repository = new DirectoryInfo(environment.ContentRootPath);
                while (
                    repository is not null && !File.Exists(Path.Combine(repository.FullName, "compose.yaml"))
                )
                {
                    repository = repository.Parent;
                }

                if (repository is not null)
                {
                    path = Path.Combine(repository.FullName, ".local", "integration-keys");
                }
            }
        }

        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            throw new InvalidOperationException(
                "Configure IntegrationSecrets:Path com a pasta absoluta de chaves partilhada pelo Admin e API."
            );
        }

        var certificatePath = configuration["DataProtection:CertificatePath"];
        if (!environment.IsDevelopment() && string.IsNullOrWhiteSpace(certificatePath))
        {
            throw new InvalidOperationException(
                "Configure DataProtection:CertificatePath para proteger as chaves das integrações."
            );
        }

        var provider = DataProtectionProvider.Create(
            new DirectoryInfo(path),
            builder =>
            {
                builder.SetApplicationName("GabineteFlow.IntegrationSecrets");
                if (!string.IsNullOrWhiteSpace(certificatePath))
                {
                    builder.ProtectKeysWithCertificate(
                        X509CertificateLoader.LoadPkcs12FromFile(
                            certificatePath,
                            configuration["DataProtection:CertificatePassword"],
                            X509KeyStorageFlags.EphemeralKeySet
                        )
                    );
                }
                else if (OperatingSystem.IsWindows())
                {
                    builder.ProtectKeysWithDpapi();
                }
            }
        );
        return new IntegrationSecretProtection(provider);
    }
}
