using Microsoft.Extensions.Caching.Memory;
using WaveformPeaks.Server;

namespace WaveformPeaks.Tests;

public sealed class PeakCacheTests
{
    private const string Id = "abc";

    private static PeakPyramid Pyramid()
    {
        var b = new PeakBuilder(8000, 1, 16);
        b.AddSamples(TestAudio.Sine(1024, 1, 100, 8000, 0.5));
        return b.BuildPyramid(4);
    }

    [Fact]
    public async Task ConcurrentMisses_LoadOnce()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions { SizeLimit = 1L << 20 });
        var store = new GatedStore(Pyramid());
        var cache = new PeakCache(memory, store);

        var requests = Enumerable.Range(0, 20).Select(_ => cache.GetAsync(Id, CancellationToken.None)).ToArray();
        store.Release();
        var results = await Task.WhenAll(requests);

        var first = Assert.IsType<CachedPeaks>(results[0]);
        foreach (var result in results)
        {
            Assert.Same(first.Index, result!.Index);
        }

        Assert.Equal(1, store.LoadCount);
    }

    [Fact]
    public async Task EntrySize_CountsBytesOfAllLevels()
    {
        // Levels total 600 shorts = 1200 bytes; the base alone (400 shorts) would fit a 1000-byte limit.
        var pyramid = new PeakPyramid(new[]
        {
            new PeakData(8000, 1, 1, 16, new short[400]),
            new PeakData(8000, 2, 1, 16, new short[200]),
        });
        using var memory = new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 });
        var store = new GatedStore(pyramid);
        store.Release();
        var cache = new PeakCache(memory, store);

        var first = await cache.GetAsync(Id, CancellationToken.None);
        Assert.NotNull(first);
        Assert.Same(pyramid, first.Index.Pyramid);

        var second = await cache.GetAsync(Id, CancellationToken.None);
        Assert.NotNull(second);
        Assert.Equal(2, store.LoadCount);
    }

    [Fact]
    public async Task InvalidateDuringLoad_DoesNotCacheStaleValue()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions { SizeLimit = 1L << 20 });
        var store = new GatedStore(Pyramid());
        var cache = new PeakCache(memory, store);

        var inFlight = cache.GetAsync(Id, CancellationToken.None);
        cache.Invalidate(Id);
        store.Release();
        Assert.NotNull(await inFlight);

        Assert.NotNull(await cache.GetAsync(Id, CancellationToken.None));
        Assert.Equal(2, store.LoadCount);
    }

    [Fact]
    public async Task FailedLoad_IsNotCached()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions { SizeLimit = 1L << 20 });
        var store = new GatedStore(Pyramid()) { FailFirst = true };
        store.Release();
        var cache = new PeakCache(memory, store);

        await Assert.ThrowsAsync<IOException>(() => cache.GetAsync(Id, CancellationToken.None));

        var result = await cache.GetAsync(Id, CancellationToken.None);
        Assert.NotNull(result);
        Assert.Equal(2, store.LoadCount);
    }

    [Fact]
    public async Task CallerCancellation_DoesNotPoisonOtherWaiters()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions { SizeLimit = 1L << 20 });
        var store = new GatedStore(Pyramid());
        var cache = new PeakCache(memory, store);
        using var cts = new CancellationTokenSource();

        var cancelled = cache.GetAsync(Id, cts.Token);
        var waiting = cache.GetAsync(Id, CancellationToken.None);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);

        store.Release();
        Assert.NotNull(await waiting);
        Assert.Equal(1, store.LoadCount);
    }

    /// <summary>Counts LoadAsync calls and holds each load until the gate is released.</summary>
    private sealed class GatedStore : IPeakStore
    {
        private readonly PeakPyramid _pyramid;
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _loadCount;

        public GatedStore(PeakPyramid pyramid) => _pyramid = pyramid;

        public int LoadCount => _loadCount;

        public bool FailFirst { get; init; }

        public void Release() => _gate.TrySetResult();

        public async Task<PeakPyramid?> LoadAsync(string id, CancellationToken cancellationToken = default)
        {
            var call = Interlocked.Increment(ref _loadCount);
            await _gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            if (FailFirst && call == 1)
            {
                throw new IOException("Simulated read failure.");
            }

            return _pyramid;
        }

        public Task SaveAsync(string id, PeakPyramid pyramid, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
