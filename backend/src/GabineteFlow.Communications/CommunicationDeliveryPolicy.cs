namespace GabineteFlow.Communications;

/// <summary>Global switch over every real SMS/email delivery.
/// Activation requires a reviewed code change, never credentials or a configuration value.</summary>
public static class CommunicationDeliveryPolicy
{
    public static bool SendingEnabled => false;
    public const string DisabledCode = "communications_disabled";
    public const string DisabledMessage =
        "Envios de SMS e email bloqueados por segurança. Nenhuma mensagem foi enviada ou colocada em fila.";
}

/// <summary>How the module reads the switch; only tests substitute it.</summary>
internal sealed class PolicyDeliveryGate : IDeliveryGate
{
    public bool SendingEnabled => CommunicationDeliveryPolicy.SendingEnabled;
}
