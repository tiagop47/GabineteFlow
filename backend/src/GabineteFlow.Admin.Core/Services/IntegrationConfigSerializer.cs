using System.Text.Json;

namespace GabineteFlow.Admin.Core.Services;

public sealed record XdConnectionConfig(
    string Host,
    int Port,
    string Database,
    string User,
    string? Password,
    int CustomerEntityType
);

public sealed record USenditConnectionConfig(string ApiKey, string? Username, string SenderName);

public sealed record MailgunConnectionConfig(
    string ApiKey,
    string Domain,
    string Region,
    string FromEmail,
    string FromName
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

    public static string SerializeUSendit(USenditConnectionConfig config) =>
        JsonSerializer.Serialize(config, JsonOptions);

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

    public static string SerializeMailgun(MailgunConnectionConfig config) =>
        JsonSerializer.Serialize(config, JsonOptions);

    public static MailgunConnectionConfig? DeserializeMailgun(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        try
        {
            return JsonSerializer.Deserialize<MailgunConnectionConfig>(raw, JsonOptions);
        }
        catch
        {
            return null;
        }
    }
}
