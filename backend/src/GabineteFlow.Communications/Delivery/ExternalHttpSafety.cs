using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;

namespace GabineteFlow.Communications;

/// <summary>Second barrier against paid requests: every IHttpClientFactory client of the host (named, typed, default,
/// any method) refuses before reaching the transport, except HTTPS requests to the provider of a channel that
/// <see cref="DeliveryConfiguration"/> reports ready (uSendit for SMS, Resend for email). With the mode Off or a channel
/// incomplete, nothing leaves. Does not cover new HttpClient(), SMTP, sockets or SQL; do not add such paths.</summary>
internal static class ExternalHttpSafety
{
    internal sealed class BlockedRequestException()
        : InvalidOperationException(
            "Pedidos HTTP externos bloqueados por segurança de custos. Nenhum pedido foi enviado."
        );

    public static IServiceCollection AddExternalHttpSafety(this IServiceCollection services)
    {
        services.AddHttpClient();
        // Fails closed: without configuration the mode is Off and every request stays blocked.
        services.TryAddSingleton(sp => new DeliveryConfiguration(
            sp.GetService<IConfiguration>() ?? new ConfigurationBuilder().Build()
        ));
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IHttpMessageHandlerBuilderFilter, ProviderOnlyFilter>()
        );
        return services;
    }

    private sealed class ProviderOnlyFilter(DeliveryConfiguration delivery) : IHttpMessageHandlerBuilderFilter
    {
        public Action<HttpMessageHandlerBuilder> Configure(Action<HttpMessageHandlerBuilder> next) =>
            builder =>
            {
                next(builder);
                builder.AdditionalHandlers.Insert(0, new ProviderOnlyHandler(delivery, builder.Name));
            };
    }

    private sealed class ProviderOnlyHandler(DeliveryConfiguration delivery, string? clientName)
        : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken ct
        )
        {
            // Decided per request, so a configuration change never leaves an old client allowed.
            // Email is pinned to the platform allowlist: a stored Resend:BaseUrl (Admin → Integrações)
            // proves readiness but can never authorize its own host.
            var uri = request.RequestUri;
            var allowed =
                uri is { Scheme: "https" }
                && new[] { delivery.Sms, delivery.Email }.Any(channel =>
                    channel.Ready
                    && (
                        channel.Channel == "email"
                            ? delivery.EmailAllowedHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase)
                            : string.Equals(
                                channel.ProviderHost,
                                uri.Host,
                                StringComparison.OrdinalIgnoreCase
                            )
                    )
                );
            allowed |=
                clientName == "USenditCredentials"
                && request.Method == HttpMethod.Post
                && uri is { Scheme: "https", Port: 443, Query: "", UserInfo: "" }
                && (uri.Host == "api.usendit.pt" || uri.Host == "apitest.usendit.pt")
                && uri.AbsolutePath == "/v2/remoteusendit.asmx/AuthenticateUser";
            return allowed ? base.SendAsync(request, ct) : throw new BlockedRequestException();
        }
    }
}
