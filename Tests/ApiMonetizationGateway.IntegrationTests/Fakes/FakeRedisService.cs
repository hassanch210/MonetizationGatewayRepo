using System;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Tasks;
using ApiMonetizationGateway.Shared.Services;

namespace ApiMonetizationGateway.IntegrationTests.Fakes;

public class FakeRedisService : IRedisService
{
    private class Entry
    {
        public string Value { get; set; } = string.Empty;
        public DateTime? ExpiresAt { get; set; }
    }

    private readonly ConcurrentDictionary<string, Entry> _store = new();
    private readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web);

    private void CleanupIfExpired(string key)
    {
        if (_store.TryGetValue(key, out var entry) && entry.ExpiresAt is DateTime dt && dt <= DateTime.UtcNow)
        {
            _store.TryRemove(key, out _);
        }
    }

    public Task<string?> GetAsync(string key)
    {
        CleanupIfExpired(key);
        if (_store.TryGetValue(key, out var entry))
        {
            return Task.FromResult<string?>(entry.Value);
        }
        return Task.FromResult<string?>(null);
    }

    public async Task<T?> GetAsync<T>(string key) where T : class
    {
        var str = await GetAsync(key);
        if (str is null) return null;
        if (typeof(T) == typeof(string)) return str as T;
        try { return JsonSerializer.Deserialize<T>(str, _jsonOptions); }
        catch { return null; }
    }

    public Task SetAsync(string key, string value, TimeSpan? expiry = null)
    {
        _store[key] = new Entry
        {
            Value = value,
            ExpiresAt = expiry.HasValue ? DateTime.UtcNow.Add(expiry.Value) : null
        };
        return Task.CompletedTask;
    }

    public Task SetAsync<T>(string key, T value, TimeSpan? expiry = null) where T : class
    {
        var json = JsonSerializer.Serialize(value, _jsonOptions);
        return SetAsync(key, json, expiry);
    }

    public Task<bool> DeleteAsync(string key)
    {
        var removed = _store.TryRemove(key, out _);
        return Task.FromResult(removed);
    }

    public Task<bool> ExistsAsync(string key)
    {
        CleanupIfExpired(key);
        return Task.FromResult(_store.ContainsKey(key));
    }

    public Task<long> IncrementAsync(string key, long value = 1, TimeSpan? expiry = null)
    {
        CleanupIfExpired(key);
        var newVal = _store.AddOrUpdate(key,
            addValueFactory: _ => new Entry
            {
                Value = value.ToString(),
                ExpiresAt = expiry.HasValue ? DateTime.UtcNow.Add(expiry.Value) : null
            },
            updateValueFactory: (_, e) =>
            {
                var current = long.TryParse(e.Value, out var l) ? l : 0;
                e.Value = (current + value).ToString();
                if (expiry.HasValue) e.ExpiresAt = DateTime.UtcNow.Add(expiry.Value);
                return e;
            });
        return Task.FromResult(long.Parse(newVal.Value));
    }

    public Task<long> DecrementAsync(string key, long value = 1)
    {
        CleanupIfExpired(key);
        if (_store.TryGetValue(key, out var e))
        {
            var current = long.TryParse(e.Value, out var l) ? l : 0;
            var next = current - value;
            e.Value = next.ToString();
            return Task.FromResult(next);
        }
        return Task.FromResult(-value);
    }

    public Task<bool> SetIfNotExistsAsync(string key, string value, TimeSpan? expiry = null)
    {
        var added = _store.TryAdd(key, new Entry
        {
            Value = value,
            ExpiresAt = expiry.HasValue ? DateTime.UtcNow.Add(expiry.Value) : null
        });
        return Task.FromResult(added);
    }

    public Task<TimeSpan?> GetExpiryAsync(string key)
    {
        if (_store.TryGetValue(key, out var e) && e.ExpiresAt.HasValue)
        {
            var remaining = e.ExpiresAt.Value - DateTime.UtcNow;
            return Task.FromResult<TimeSpan?>(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero);
        }
        return Task.FromResult<TimeSpan?>(null);
    }

    public Task<bool> ExpireAsync(string key, TimeSpan expiry)
    {
        if (_store.TryGetValue(key, out var e))
        {
            e.ExpiresAt = DateTime.UtcNow.Add(expiry);
            return Task.FromResult(true);
        }
        return Task.FromResult(false);
    }
}
