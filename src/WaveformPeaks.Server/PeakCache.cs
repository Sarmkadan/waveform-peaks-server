using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.Extensions.Caching.Memory;

namespace WaveformPeaks.Server;

/// <summary>A cached index together with a content version of its base level, used for ETags.</summary>
/// <param name="Index">The tile index over the pyramid.</param>
/// <param name="Version">Lowercase hex SHA-256 of the base level's .dat bytes. Equal audio yields an equal version.</param>
public sealed record CachedPeaks(TileIndex Index, string Version);

/// <summary>Caches loaded <see cref="TileIndex"/> instances so repeated tile requests skip storage reads.</summary>
public sealed class PeakCache
{
    private readonly IMemoryCache _cache;
    private readonly IPeakStore _store;
    private readonly ConcurrentDictionary<string, Lazy<Task<CachedPeaks?>>> _inFlight = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long> _generations = new(StringComparer.Ordinal);

    /// <summary>Creates the cache.</summary>
    public PeakCache(IMemoryCache cache, IPeakStore store)
    {
        _cache = cache;
        _store = store;
    }

    /// <summary>
    /// Gets the index and content version for an id, loading it from the store on a miss. Null when not stored.
    /// The version is computed once per load, not per request. Concurrent misses for one id share a single load,
    /// which runs to completion even if the caller that started it is cancelled; each caller only stops waiting.
    /// Failed loads are not cached.
    /// </summary>
    public async Task<CachedPeaks?> GetAsync(string id, CancellationToken cancellationToken)
    {
        if (_cache.TryGetValue(id, out CachedPeaks? cached))
        {
            return cached;
        }

        var load = _inFlight.GetOrAdd(id, _ => NewLoad(id));
        return await load.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Drops a cached entry. A load already in progress for the id will not be cached when it finishes,
    /// and later requests start a new load instead of joining it.
    /// </summary>
    public void Invalidate(string id)
    {
        _generations.AddOrUpdate(id, 1, (_, generation) => generation + 1);
        _inFlight.TryRemove(id, out _);
        _cache.Remove(id);
    }

    private Lazy<Task<CachedPeaks?>> NewLoad(string id)
    {
        Lazy<Task<CachedPeaks?>>? load = null;
        load = new Lazy<Task<CachedPeaks?>>(() => LoadAsync(id, load!));
        return load;
    }

    private async Task<CachedPeaks?> LoadAsync(string id, Lazy<Task<CachedPeaks?>> self)
    {
        var generation = CurrentGeneration(id);
        try
        {
            var pyramid = await _store.LoadAsync(id, CancellationToken.None).ConfigureAwait(false);
            if (pyramid is null)
            {
                return null;
            }

            var version = Convert.ToHexString(SHA256.HashData(PeakFile.ToBytes(pyramid.Base))).ToLowerInvariant();
            var cached = new CachedPeaks(new TileIndex(pyramid), version);
            if (CurrentGeneration(id) == generation)
            {
                var size = pyramid.Levels.Sum(level => (long)level.Data.Length * sizeof(short));
                _cache.Set(id, cached, new MemoryCacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(10), Size = size });
            }

            return cached;
        }
        finally
        {
            _inFlight.TryRemove(new KeyValuePair<string, Lazy<Task<CachedPeaks?>>>(id, self));
        }
    }

    private long CurrentGeneration(string id) => _generations.TryGetValue(id, out var generation) ? generation : 0;
}
