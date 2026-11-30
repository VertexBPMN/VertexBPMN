using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;

namespace VertexBPMN.Application.Handlers;

internal sealed class ContextEnrichmentCache : IDisposable
{
    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = 8 * 1024 * 1024 });

    public void Write(string tenant, string key, Dictionary<string, object> data, int seconds)
    {
        var snapshot = JsonSerializer.SerializeToUtf8Bytes(data);
        var size = snapshot.LongLength + (2L * (tenant.Length + key.Length)) + 128;
        _cache.Set((tenant, key), snapshot, new MemoryCacheEntryOptions().SetSize(size).SetAbsoluteExpiration(TimeSpan.FromSeconds(seconds)));
    }

    public Dictionary<string, object>? Read(string tenant, string key) =>
        _cache.TryGetValue((tenant, key), out byte[]? snapshot) && snapshot is not null
            ? JsonSerializer.Deserialize<Dictionary<string, object>>(snapshot)
            : null;

    public void Dispose() => _cache.Dispose();
}
