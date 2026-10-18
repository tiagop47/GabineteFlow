namespace GabineteFlow.Application.Abstractions;

// Activation requires a reviewed implementation change, never credentials or a configuration switch.
public static class CommunicationDeliveryPolicy
{
    public static bool SendingEnabled => false;
    public const string DisabledCode = "communications_disabled";
    public const string DisabledMessage = "Envios de SMS e email bloqueados por segurança. Nenhuma mensagem foi enviada ou colocada em fila.";
}

public sealed class CommunicationDeliveryDisabledException() : InvalidOperationException(CommunicationDeliveryPolicy.DisabledMessage);
