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

    private static PeakPyramid PyramidOfSamples(int samples)
    {
        var b = new PeakBuilder(8000, 1, 16);
        b.AddSamples(TestAudio.Sine(samples, 1, 100, 8000, 0.5));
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

    [Fact]
    public async Task SecondGet_ReturnsCachedInstance_AndLoadsOnce()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions { SizeLimit = 1L << 20 });
        var store = new CountingStore();
        await store.SaveAsync(Id, Pyramid());
        var cache = new PeakCache(memory, store);

        var first = await cache.GetAsync(Id, CancellationToken.None);
        var second = await cache.GetAsync(Id, CancellationToken.None);

        Assert.NotNull(first);
        Assert.Same(first.Index, second!.Index);
        Assert.Equal(1, store.LoadCount);
    }

    [Fact]
    public async Task UnknownId_ReturnsNull_AndIsNotCached()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions { SizeLimit = 1L << 20 });
        var store = new CountingStore();
        var cache = new PeakCache(memory, store);

        Assert.Null(await cache.GetAsync("missing", CancellationToken.None));
        Assert.Null(await cache.GetAsync("missing", CancellationToken.None));

        Assert.Equal(2, store.LoadCount);
    }

    [Fact]
    public async Task Invalidate_ThenGet_ReloadsAndReflectsResavedPyramid()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions { SizeLimit = 1L << 20 });
        var store = new CountingStore();
        await store.SaveAsync(Id, PyramidOfSamples(1024));
        var cache = new PeakCache(memory, store);
        Assert.NotNull(await cache.GetAsync(Id, CancellationToken.None));

        var resaved = PyramidOfSamples(2048);
        await store.SaveAsync(Id, resaved);
        cache.Invalidate(Id);

        var reloaded = await cache.GetAsync(Id, CancellationToken.None);
        Assert.NotNull(reloaded);
        Assert.Same(resaved, reloaded.Index.Pyramid);
        Assert.Equal(2, store.LoadCount);
    }

    [Fact]
    public async Task EntryOverSizeLimit_IsReturnedButNotStored()
    {
        // The base level alone is 200 bytes, far above the 10-byte limit, so MemoryCache refuses the entry.
        var pyramid = new PeakPyramid(new[] { new PeakData(8000, 1, 1, 16, new short[100]) });
        using var memory = new MemoryCache(new MemoryCacheOptions { SizeLimit = 10 });
        var store = new CountingStore();
        await store.SaveAsync(Id, pyramid);
        var cache = new PeakCache(memory, store);

        var first = await cache.GetAsync(Id, CancellationToken.None);
        Assert.NotNull(first);
        Assert.Same(pyramid, first.Index.Pyramid);

        var second = await cache.GetAsync(Id, CancellationToken.None);
        Assert.NotNull(second);
        Assert.Equal(2, store.LoadCount);
    }

    [Fact]
    public async Task SlidingExpiration_KeepsEntryWhileAccessed_ThenExpires()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        using var memory = new MemoryCache(new MemoryCacheOptions { SizeLimit = 1L << 20, Clock = clock });
        var store = new CountingStore();
        await store.SaveAsync(Id, Pyramid());
        var cache = new PeakCache(memory, store);

        Assert.NotNull(await cache.GetAsync(Id, CancellationToken.None));

        clock.Advance(TimeSpan.FromMinutes(9));
        Assert.NotNull(await cache.GetAsync(Id, CancellationToken.None));
        clock.Advance(TimeSpan.FromMinutes(9));
        Assert.NotNull(await cache.GetAsync(Id, CancellationToken.None));
        Assert.Equal(1, store.LoadCount);

        clock.Advance(TimeSpan.FromMinutes(11));
        Assert.NotNull(await cache.GetAsync(Id, CancellationToken.None));
        Assert.Equal(2, store.LoadCount);
    }

    [Fact]
    public async Task ConcurrentColdGets_AllReturnUsableIndex()
    {
        // The load count is not asserted: single-flight is pinned by ConcurrentMisses_LoadOnce,
        // and a stricter concurrency contract is a separate queued task.
        using var memory = new MemoryCache(new MemoryCacheOptions { SizeLimit = 1L << 20 });
        var store = new CountingStore();
        var pyramid = Pyramid();
        await store.SaveAsync(Id, pyramid);
        var cache = new PeakCache(memory, store);

        var results = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(_ => Task.Run(() => cache.GetAsync(Id, CancellationToken.None))));

        foreach (var result in results)
        {
            Assert.NotNull(result);
            Assert.Same(pyramid, result.Index.Pyramid);
        }
    }

    /// <summary>Clock the test moves forward by hand, so sliding expiration does not depend on wall time.</summary>
    private sealed class ManualClock : Microsoft.Extensions.Internal.ISystemClock
    {
        private DateTimeOffset _now;

        public ManualClock(DateTimeOffset start) => _now = start;

        public DateTimeOffset UtcNow => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    /// <summary>Wraps <see cref="InMemoryPeakStore"/> and counts LoadAsync calls.</summary>
    private sealed class CountingStore : IPeakStore
    {
        private readonly InMemoryPeakStore _inner = new();
        private int _loadCount;

        public int LoadCount => _loadCount;

        public Task SaveAsync(string id, PeakPyramid pyramid, CancellationToken cancellationToken = default) =>
            _inner.SaveAsync(id, pyramid, cancellationToken);

        public Task<PeakPyramid?> LoadAsync(string id, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _loadCount);
            return _inner.LoadAsync(id, cancellationToken);
        }

        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) =>
            _inner.DeleteAsync(id, cancellationToken);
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
