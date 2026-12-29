using System.Collections.Frozen;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Primitives;

namespace GabineteFlow.Communications;

/// <summary>Host-owned storage of the SMS account belonging exclusively to one organization.</summary>
public interface ISmsAccountSource
{
    public const string AccountRevisionKey = "USendit:AccountRevision";

    Task<IReadOnlyDictionary<string, string?>?> LoadAsync(Guid organizationId, CancellationToken ct);
}

internal sealed class StoredSmsAccounts;

internal sealed class SingleSmsAccount;

/// <summary>A snapshot per operation, isolated across concurrent requests and background dispatches.</summary>
internal sealed class SmsAccountConfiguration(
    IConfiguration baseline,
    bool storedAccounts,
    bool singleAccount = false
) : IConfiguration, IDisposable
{
    internal static IReadOnlyDictionary<string, string?> BlankCredentials { get; } =
        new Dictionary<string, string?>
        {
            ["USendit:Username"] = "",
            ["USendit:Password"] = "",
            ["USendit:Sender"] = "",
        }.ToFrozenDictionary();

    private readonly AsyncLocal<IConfiguration?> current = new();

    private readonly IConfigurationRoot? disabled = storedAccounts
        ? new ConfigurationBuilder()
            .AddConfiguration(baseline)
            .AddInMemoryCollection(BlankCredentials)
            .AddInMemoryCollection([new KeyValuePair<string, string?>("Communications:Delivery:Mode", "Off")])
            .Build()
        : null;

    public IConfiguration Baseline => baseline;
    public bool StoredAccounts => storedAccounts;

    /// <summary>The provider balance is the authority (account owned by the organization): the internal wallet
    /// is neither required nor charged. Only the shared platform account of the legacy path uses the wallet.</summary>
    public bool ProviderBalance => storedAccounts || singleAccount;

    private IConfiguration Current => current.Value ?? disabled ?? baseline;

    public IDisposable Begin(IReadOnlyDictionary<string, string?>? settings)
    {
        var previous = current.Value;
        var baseConfig = disabled ?? baseline;
        var overlay = settings is { Count: > 0 }
            ? new ConfigurationBuilder().AddConfiguration(baseConfig).AddInMemoryCollection(settings).Build()
            : null;
        current.Value = overlay ?? baseConfig;
        return new Restore(() =>
        {
            current.Value = previous;
            (overlay as IDisposable)?.Dispose();
        });
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        private Action? restoreScope = restore;

        public void Dispose()
        {
            Interlocked.Exchange(ref restoreScope, null)?.Invoke();
        }
    }

    public void Dispose()
    {
        (disabled as IDisposable)?.Dispose();
    }

    public string? this[string key]
    {
        get => Current[key];
        set => throw new NotSupportedException();
    }

    public IEnumerable<IConfigurationSection> GetChildren()
    {
        return Current.GetChildren();
    }

    public IChangeToken GetReloadToken()
    {
        return baseline.GetReloadToken();
    }

    public IConfigurationSection GetSection(string key)
    {
        return Current.GetSection(key);
    }
}
