using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;

namespace GabineteFlow.Communications;

/// <summary>Second barrier against paid requests: every IHttpClientFactory client of the host (named, typed, default,
/// any method or destination) refuses before reaching the transport. Does not cover new HttpClient(), SMTP, sockets
/// or SQL; do not add such paths. Lifting it is a deliberate code change together with
/// <see cref="CommunicationDeliveryPolicy"/>.</summary>
internal static class ExternalHttpSafety
{
    public static IServiceCollection AddExternalHttpSafety(this IServiceCollection services)
    {
        services.AddHttpClient();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHttpMessageHandlerBuilderFilter, BlockExternalHttpFilter>());
        return services;
    }

    private sealed class BlockExternalHttpFilter : IHttpMessageHandlerBuilderFilter
    {
        public Action<HttpMessageHandlerBuilder> Configure(Action<HttpMessageHandlerBuilder> next) =>
            builder =>
            {
                next(builder);
                builder.AdditionalHandlers.Insert(0, new BlockExternalHttpHandler());
            };
    }

    private sealed class BlockExternalHttpHandler : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            throw new InvalidOperationException(
                "Pedidos HTTP externos bloqueados por segurança de custos. Nenhum pedido foi enviado.");
    }
}
