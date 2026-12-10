using Microsoft.Extensions.Caching.Memory;

namespace WaveformPeaks.Server;

/// <summary>Caches loaded <see cref="TileIndex"/> instances so repeated tile requests skip storage reads.</summary>
public sealed class PeakCache
{
    private readonly IMemoryCache _cache;
    private readonly IPeakStore _store;

    /// <summary>Creates the cache.</summary>
    public PeakCache(IMemoryCache cache, IPeakStore store)
    {
        _cache = cache;
        _store = store;
    }

    /// <summary>Gets the index for an id, loading it from the store on a miss. Null when not stored.</summary>
    public async Task<TileIndex?> GetAsync(string id, CancellationToken cancellationToken)
    {
        if (_cache.TryGetValue(id, out TileIndex? index))
        {
            return index;
        }

        var pyramid = await _store.LoadAsync(id, cancellationToken).ConfigureAwait(false);
        if (pyramid is null)
        {
            return null;
        }

        index = new TileIndex(pyramid);
        _cache.Set(id, index, new MemoryCacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(10), Size = pyramid.Base.Data.Length });
        return index;
    }

    /// <summary>Drops a cached entry.</summary>
    public void Invalidate(string id) => _cache.Remove(id);
}
