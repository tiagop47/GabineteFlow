using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;

namespace GabineteFlow.Communications;

/// <summary>A module's per-request permission for a ready provider, limited to HTTPS by the shared guard.</summary>
public interface IExternalHttpAllowance
{
    bool Allows(string? clientName, HttpRequestMessage request, Uri uri);
}

/// <summary>Guards the named, typed and default clients created by IHttpClientFactory.</summary>
public static class ExternalHttpSafety
{
    internal sealed class BlockedRequestException()
        : InvalidOperationException(
            "Pedidos HTTP externos bloqueados por segurança de custos. Nenhum pedido foi enviado."
        );

    internal static bool IsProviderEndpoint(Uri uri)
    {
        return uri.Scheme == Uri.UriSchemeHttps
            && uri.IsDefaultPort
            && string.IsNullOrEmpty(uri.UserInfo)
            && string.IsNullOrEmpty(uri.Query)
            && string.IsNullOrEmpty(uri.Fragment);
    }

    public static IServiceCollection AddExternalHttpAllowance<T>(this IServiceCollection services)
        where T : class, IExternalHttpAllowance
    {
        services.AddHttpClient();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IHttpMessageHandlerBuilderFilter, ProviderOnlyFilter>()
        );
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IExternalHttpAllowance, T>());
        return services;
    }

    internal static IServiceCollection AddExternalHttpSafety(this IServiceCollection services)
    {
        services.TryAddSingleton(sp => new DeliveryConfiguration(
            sp.GetService<IConfiguration>() ?? new ConfigurationBuilder().Build()
        ));
        return services.AddExternalHttpAllowance<CommunicationsAllowance>();
    }

    private sealed class ProviderOnlyFilter(IEnumerable<IExternalHttpAllowance> allowances)
        : IHttpMessageHandlerBuilderFilter
    {
        public Action<HttpMessageHandlerBuilder> Configure(Action<HttpMessageHandlerBuilder> next)
        {
            return builder =>
            {
                next(builder);
                builder.AdditionalHandlers.Insert(0, new ProviderOnlyHandler(allowances, builder.Name));
            };
        }
    }

    private sealed class ProviderOnlyHandler(
        IEnumerable<IExternalHttpAllowance> allowances,
        string? clientName
    ) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken ct
        )
        {
            return
                request.RequestUri is { Scheme: "https" } uri
                && allowances.Any(x => x.Allows(clientName, request, uri))
                ? base.SendAsync(request, ct)
                : throw new BlockedRequestException();
        }
    }

    private sealed class CommunicationsAllowance(DeliveryConfiguration delivery) : IExternalHttpAllowance
    {
        public bool Allows(string? clientName, HttpRequestMessage request, Uri uri)
        {
            if (!IsProviderEndpoint(uri))
            {
                return false;
            }

            // Decisions are current for each request; an Admin-entered Resend URL cannot authorize its own host.
            var ready = new[] { delivery.Sms, delivery.Email }.Any(channel =>
                channel.Ready
                && (
                    channel.Channel == "email"
                        ? delivery.EmailAllowedHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase)
                        : string.Equals(channel.ProviderHost, uri.Host, StringComparison.OrdinalIgnoreCase)
                )
            );
            return ready
                || (
                    clientName == "USenditCredentials"
                    && request.Method == HttpMethod.Post
                    && (uri.Host == "api.usendit.pt" || uri.Host == "apitest.usendit.pt")
                    && uri.AbsolutePath == "/v2/remoteusendit.asmx/AuthenticateUser"
                );
        }
    }
}
