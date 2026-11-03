using System.Text.Json;
using GabineteFlow.Admin.Domain.Enums;

namespace GabineteFlow.Admin.Core.Services;

public sealed record XdConnectionConfig(
    string Host,
    int Port,
    string Database,
    string User,
    string? Password,
    int CustomerEntityType,
    bool ContactWriteEnabled = false
);

public sealed record USenditConnectionConfig(
    string Username,
    string Password,
    string SenderName,
    string Mode,
    decimal PricePerSegmentPortugal,
    decimal PricePerSegmentInternational,
    int DailyLimitOrg,
    int DailyLimitPlatform,
    string? Endpoint = null
);

public static class IntegrationConfigSerializer
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
    };

    public static string Serialize(XdConnectionConfig config) =>
        JsonSerializer.Serialize(config, JsonOptions);

    public static XdConnectionConfig? Deserialize(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        try
        {
            return JsonSerializer.Deserialize<XdConnectionConfig>(raw, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public static XdConnectionConfig? DeserializeXd(
        string raw,
        Guid organizationId,
        IntegrationSecretProtection? protection
    )
    {
        var readable =
            protection?.Read(organizationId, raw, IntegrationProvider.Xd)
            ?? (raw.TrimStart().StartsWith('{') ? raw : null);
        return readable is null ? null : Deserialize(readable);
    }

    public static string SerializeUSendit(USenditConnectionConfig config) =>
        JsonSerializer.Serialize(config, JsonOptions);

    public static USenditConnectionConfig? DeserializeUSendit(
        string raw,
        Guid organizationId,
        IntegrationSecretProtection? protection
    )
    {
        var readable =
            protection?.Read(organizationId, raw) ?? (raw.TrimStart().StartsWith('{') ? raw : null);
        return readable is null ? null : DeserializeUSendit(readable);
    }

    public static USenditConnectionConfig? DeserializeUSendit(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        try
        {
            return JsonSerializer.Deserialize<USenditConnectionConfig>(raw, JsonOptions);
        }
        catch
        {
            return null;
        }
    }
}
