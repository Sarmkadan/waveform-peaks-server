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

    /// <summary>Creates the cache.</summary>
    public PeakCache(IMemoryCache cache, IPeakStore store)
    {
        _cache = cache;
        _store = store;
    }

    /// <summary>
    /// Gets the index and content version for an id, loading it from the store on a miss. Null when not stored.
    /// The version is computed once per load, not per request.
    /// </summary>
    public async Task<CachedPeaks?> GetAsync(string id, CancellationToken cancellationToken)
    {
        if (_cache.TryGetValue(id, out CachedPeaks? cached))
        {
            return cached;
        }

        var pyramid = await _store.LoadAsync(id, cancellationToken).ConfigureAwait(false);
        if (pyramid is null)
        {
            return null;
        }

        var version = Convert.ToHexString(SHA256.HashData(PeakFile.ToBytes(pyramid.Base))).ToLowerInvariant();
        cached = new CachedPeaks(new TileIndex(pyramid), version);
        _cache.Set(id, cached, new MemoryCacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(10), Size = pyramid.Base.Data.Length });
        return cached;
    }

    /// <summary>Drops a cached entry.</summary>
    public void Invalidate(string id) => _cache.Remove(id);
}
