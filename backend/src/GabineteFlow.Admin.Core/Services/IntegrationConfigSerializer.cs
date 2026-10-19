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
}
