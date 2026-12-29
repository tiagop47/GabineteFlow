using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Primitives;

namespace GabineteFlow.Communications;

// The portal charges the same atomic counters as the outbox, with a lower admission ceiling.
internal sealed class PortalEmailBudget(IConfiguration source) : IConfiguration
{
    public string? this[string key]
    {
        get
        {
            var value = source[key];
            if (
                key
                is "Communications:Limits:EmailsPerOrganizationPerDay"
                    or "Communications:Limits:EmailsPlatformPerDay"
            )
            {
                return int.TryParse(value, out var limit) && limit > 0
                    ? (limit / 2).ToString(CultureInfo.InvariantCulture)
                    : "0";
            }

            return value;
        }
        set => throw new NotSupportedException();
    }

    public IEnumerable<IConfigurationSection> GetChildren()
    {
        return source.GetChildren();
    }

    public IChangeToken GetReloadToken()
    {
        return source.GetReloadToken();
    }

    public IConfigurationSection GetSection(string key)
    {
        return source.GetSection(key);
    }
}
