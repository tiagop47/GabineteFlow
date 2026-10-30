using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Primitives;

namespace GabineteFlow.Communications;

/// <summary>Host-owned storage of the SMS account belonging exclusively to one organization.</summary>
public interface ISmsAccountSource
{
    Task<IReadOnlyDictionary<string, string?>?> LoadAsync(Guid organizationId, CancellationToken ct);
}

internal sealed class StoredSmsAccounts;

internal sealed class SingleSmsAccount;

/// <summary>A snapshot per operation, isolated across concurrent requests and background dispatches.</summary>
internal sealed class SmsAccountConfiguration(
    IConfiguration baseline,
    bool storedAccounts,
    bool singleAccount = false
) : IConfiguration
{
    private readonly AsyncLocal<IConfiguration?> current = new();
    public IConfiguration Baseline => baseline;
    public bool StoredAccounts => storedAccounts;

    /// <summary>The provider balance is the authority (account owned by the organization): the internal wallet
    /// is neither required nor charged. Only the shared platform account of the legacy path uses the wallet.</summary>
    public bool ProviderBalance => storedAccounts || singleAccount;

    private IConfiguration Current => current.Value ?? (storedAccounts ? Disabled : baseline);
    private IConfiguration Disabled =>
        new ConfigurationBuilder()
            .AddConfiguration(baseline)
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["USendit:Username"] = "",
                    ["USendit:Password"] = "",
                    ["USendit:Sender"] = "",
                    ["Communications:Delivery:Mode"] = "Off",
                }
            )
            .Build();

    public IDisposable Begin(IReadOnlyDictionary<string, string?>? settings)
    {
        var previous = current.Value;
        current.Value = storedAccounts
            ? new ConfigurationBuilder()
                .AddConfiguration(Disabled)
                .AddInMemoryCollection(settings ?? new Dictionary<string, string?>())
                .Build()
            : baseline;
        return new Restore(() => current.Value = previous);
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }

    public string? this[string key]
    {
        get => Current[key];
        set => throw new NotSupportedException();
    }

    public IEnumerable<IConfigurationSection> GetChildren() => Current.GetChildren();

    public IChangeToken GetReloadToken() => baseline.GetReloadToken();

    public IConfigurationSection GetSection(string key) => Current.GetSection(key);
}
