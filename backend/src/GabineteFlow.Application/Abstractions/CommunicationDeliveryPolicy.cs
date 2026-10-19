namespace GabineteFlow.Application.Abstractions;

// Activation requires a reviewed implementation change, never credentials or a configuration switch.
public static class CommunicationDeliveryPolicy
{
    public static bool SendingEnabled => false;
    public const string DisabledCode = "communications_disabled";
    public const string DisabledMessage =
        "Envios de SMS e email bloqueados por segurança. Nenhuma mensagem foi enviada ou colocada em fila.";
}

/// <summary>The communications module reads the switch through this gate; only tests replace it.</summary>
public sealed class PolicyDeliveryGate : GabineteFlow.Communications.IDeliveryGate
{
    public bool SendingEnabled => CommunicationDeliveryPolicy.SendingEnabled;
}

public sealed class CommunicationDeliveryDisabledException()
    : InvalidOperationException(CommunicationDeliveryPolicy.DisabledMessage);
