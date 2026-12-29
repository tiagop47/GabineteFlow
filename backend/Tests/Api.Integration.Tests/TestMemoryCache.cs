using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Primitives;

namespace GabineteFlow.Api.Integration.Tests;

/// <summary>Deterministic <see cref="IMemoryCache"/> for HTTP tests: relative expirations are measured
/// against <see cref="UtcNow"/>, which the test advances manually instead of waiting on the wall clock.</summary>
internal sealed class TestMemoryCache : IMemoryCache
{
    private readonly Dictionary<object, (object? Value, DateTimeOffset ExpiresAt)> _entries = [];

    public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UtcNow;

    public ICacheEntry CreateEntry(object key) => new Entry(key, this);

    public bool TryGetValue(object key, out object? value)
    {
        if (_entries.TryGetValue(key, out var entry) && entry.ExpiresAt > UtcNow)
        {
            value = entry.Value;
            return true;
        }
        value = null;
        return false;
    }

    public void Remove(object key) => _entries.Remove(key);

    public void Dispose() { }

    private sealed class Entry(object key, TestMemoryCache owner) : ICacheEntry
    {
        private bool _disposed;

        public object Key { get; } = key;
        public object? Value { get; set; }
        public DateTimeOffset? AbsoluteExpiration { get; set; }
        public TimeSpan? AbsoluteExpirationRelativeToNow { get; set; }
        public TimeSpan? SlidingExpiration { get; set; }
        public IList<IChangeToken> ExpirationTokens { get; } = [];
        public IList<PostEvictionCallbackRegistration> PostEvictionCallbacks { get; } = [];
        public CacheItemPriority Priority { get; set; } = CacheItemPriority.Normal;
        public long? Size { get; set; }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            DateTimeOffset expiresAt;
            if (AbsoluteExpiration is { } absolute)
                expiresAt = absolute;
            else if (AbsoluteExpirationRelativeToNow is { } relative)
                expiresAt = owner.UtcNow + relative;
            else
                expiresAt = DateTimeOffset.MaxValue;
            owner._entries[Key] = (Value, expiresAt);
        }
    }
}
