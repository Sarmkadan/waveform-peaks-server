using System.Collections.Concurrent;

namespace WaveformPeaks;

/// <summary>Thread-safe in-process store, intended for tests and ephemeral deployments.</summary>
public sealed class InMemoryPeakStore : IPeakStore
{
    private readonly ConcurrentDictionary<string, PeakPyramid> _items = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public Task SaveAsync(string id, PeakPyramid pyramid, CancellationToken cancellationToken = default)
    {
        PeakStoreIds.Validate(id);
        ArgumentNullException.ThrowIfNull(pyramid);
        _items[id] = pyramid;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<PeakPyramid?> LoadAsync(string id, CancellationToken cancellationToken = default)
    {
        PeakStoreIds.Validate(id);
        return Task.FromResult(_items.TryGetValue(id, out var p) ? p : null);
    }

    /// <inheritdoc />
    public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default)
    {
        PeakStoreIds.Validate(id);
        return Task.FromResult(_items.TryRemove(id, out _));
    }
}
