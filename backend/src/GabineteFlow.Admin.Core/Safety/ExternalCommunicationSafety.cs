using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;

namespace GabineteFlow.Admin.Core.Safety;

/// <summary>
/// Deliberately closed until durable deduplication, causality and cost limits exist.
/// Neither stored provider credentials nor configuration can enable a paid request.
/// </summary>
public static class ExternalCommunicationSafety
{
    public const string DisabledCode = GabineteFlow
        .Application
        .Abstractions
        .CommunicationDeliveryPolicy
        .DisabledCode;
    public const string DisabledMessage = GabineteFlow
        .Application
        .Abstractions
        .CommunicationDeliveryPolicy
        .DisabledMessage;

    public static IServiceCollection AddExternalCommunicationSafety(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        var mode = configuration["Communications:Mode"];
        if (mode is not null && !string.Equals(mode, "Disabled", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "Communications:Mode só suporta Disabled. O envio real não está autorizado nesta versão."
            );

        services.AddHttpClient();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IHttpMessageHandlerBuilderFilter, BlockExternalHttpFilter>()
        );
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
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken ct
        ) =>
            throw new InvalidOperationException(
                "Pedidos HTTP externos bloqueados por segurança de custos. Nenhum pedido foi enviado."
            );
    }
}
