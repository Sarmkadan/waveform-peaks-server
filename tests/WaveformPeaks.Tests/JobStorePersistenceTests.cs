using System.Globalization;
using Microsoft.Data.Sqlite;

namespace WaveformPeaks.Tests;

public sealed class JobStorePersistenceTests : IDisposable
{
    private readonly List<string> _dirs = new();
    private readonly List<JobStore> _stores = new();

    public void Dispose()
    {
        foreach (var store in _stores)
        {
            store.Dispose();
        }

        // Pooled handles and WAL side files keep the database open (Windows) until the pools are cleared.
        SqliteConnection.ClearAllPools();
        foreach (var dir in _dirs)
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    private JobStore Memory()
    {
        var store = new JobStore("Data Source=:memory:");
        _stores.Add(store);
        return store;
    }

    private string NewDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "jobstore-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _dirs.Add(dir);
        return dir;
    }

    private JobStore OpenFile(string dir)
    {
        // Parameters are bound, so the path is passed through unchanged.
        var store = new JobStore($"Data Source={dir}/jobs.db");
        _stores.Add(store);
        return store;
    }

    [Fact]
    public async Task Reopen_PreservesJobsAndMetadata()
    {
        var dir = NewDir();
        var first = OpenFile(dir);
        var created = await first.CreateAsync("a", "/srv/a.wav");
        await first.MarkCompletedAsync("a", 44100, 2, 12.5);
        var before = await first.GetAsync("a");
        await first.DisposeAsync();

        var reopened = OpenFile(dir);
        var job = await reopened.GetAsync("a");

        Assert.NotNull(job);
        Assert.Equal(JobStatus.Completed, job.Status);
        Assert.Equal(44100, job.SampleRate);
        Assert.Equal(2, job.Channels);
        Assert.Equal(12.5, job.DurationSeconds);
        Assert.Equal("/srv/a.wav", job.SourcePath);
        Assert.Equal(created.CreatedAt.UtcTicks, job.CreatedAt.UtcTicks);
        Assert.Equal(before!.UpdatedAt.UtcTicks, job.UpdatedAt.UtcTicks);
        Assert.Equal(before.UpdatedAt.Offset, job.UpdatedAt.Offset);
    }

    [Fact]
    public async Task Reopen_ListUnfinished_ReturnsQueuedAndRunningOldestFirst()
    {
        var dir = NewDir();
        var first = OpenFile(dir);
        await first.CreateAsync("q1", "p");
        await Task.Delay(5);
        await first.CreateAsync("r1", "p");
        await Task.Delay(5);
        await first.CreateAsync("q2", "p");
        await Task.Delay(5);
        await first.CreateAsync("done", "p");
        await first.MarkRunningAsync("r1");
        await first.MarkCompletedAsync("done", 8000, 1, 1.0);
        await first.DisposeAsync();

        var reopened = OpenFile(dir);
        var ids = (await reopened.ListUnfinishedAsync()).Select(j => j.Id).ToArray();

        Assert.Equal(new[] { "q1", "r1", "q2" }, ids);
    }

    [Fact]
    public async Task Constructor_OnExistingDatabase_DoesNotDropData()
    {
        var dir = NewDir();
        var first = OpenFile(dir);
        await first.CreateAsync("a", "p");
        await first.DisposeAsync();

        var second = OpenFile(dir);
        await second.DisposeAsync();
        var third = OpenFile(dir);

        Assert.NotNull(await third.GetAsync("a"));
    }

    [Fact]
    public async Task ConcurrentCreateAndGet_NoErrors()
    {
        var store = Memory();

        var workers = Enumerable.Range(0, 16).Select(w => Task.Run(async () =>
        {
            for (var i = 0; i < 50; i++)
            {
                var id = $"w{w}-{i}";
                await store.CreateAsync(id, "p");
                Assert.NotNull(await store.GetAsync(id));
            }
        }));
        await Task.WhenAll(workers);

        for (var w = 0; w < 16; w++)
        {
            for (var i = 0; i < 50; i++)
            {
                Assert.NotNull(await store.GetAsync($"w{w}-{i}"));
            }
        }
    }

    [Fact]
    public async Task ConcurrentStatusUpdates_LastWriteIsConsistent()
    {
        var store = Memory();
        await store.CreateAsync("a", "p");

        var workers = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            for (var i = 0; i < 100; i++)
            {
                await store.MarkRunningAsync("a");
                await store.MarkFailedAsync("a", "boom");
            }
        }));
        await Task.WhenAll(workers);

        var job = await store.GetAsync("a");
        Assert.NotNull(job);
        switch (job.Status)
        {
            case JobStatus.Running:
                Assert.Null(job.Error);
                break;
            case JobStatus.Failed:
                Assert.NotNull(job.Error);
                break;
            default:
                Assert.Fail($"Unexpected status {job.Status}");
                break;
        }
    }

    [Fact]
    public async Task Create_DuplicateId_ThrowsSqliteConstraint()
    {
        var store = Memory();
        var original = await store.CreateAsync("a", "/first.wav");

        var ex = await Assert.ThrowsAsync<SqliteException>(() => store.CreateAsync("a", "/second.wav"));

        Assert.Equal(19, ex.SqliteErrorCode);
        var job = await store.GetAsync("a");
        Assert.NotNull(job);
        Assert.Equal("/first.wav", job.SourcePath);
        Assert.Equal(original.CreatedAt.UtcTicks, job.CreatedAt.UtcTicks);
    }

    [Fact]
    public async Task Create_CancelledToken_ThrowsAndInsertsNothing()
    {
        var store = Memory();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.CreateAsync("a", "p", cts.Token));

        Assert.Null(await store.GetAsync("a"));
    }

    [Fact]
    public async Task MarkRunning_UnknownId_IsNoOp()
    {
        var store = Memory();

        await store.MarkRunningAsync("missing");

        Assert.Null(await store.GetAsync("missing"));
    }

    [Fact]
    public async Task MarkFailed_ThenCompleted_ClearsError()
    {
        var store = Memory();
        await store.CreateAsync("a", "p");
        await store.MarkFailedAsync("a", "boom");
        Assert.Equal("boom", (await store.GetAsync("a"))!.Error);

        await store.MarkCompletedAsync("a", 8000, 1, 2.0);

        var job = await store.GetAsync("a");
        Assert.Equal(JobStatus.Completed, job!.Status);
        Assert.Null(job.Error);
    }

    [Fact]
    public async Task MarkCompleted_UpdatesUpdatedAtButNotCreatedAt()
    {
        var store = Memory();
        var created = await store.CreateAsync("a", "p");
        var previous = (await store.GetAsync("a"))!.UpdatedAt;

        await store.MarkCompletedAsync("a", 8000, 1, 2.0);

        var job = await store.GetAsync("a");
        Assert.True(job!.UpdatedAt >= previous);
        Assert.Equal(created.CreatedAt.UtcTicks, job.CreatedAt.UtcTicks);
    }

    [Fact]
    public async Task SourcePath_WithQuotesAndUnicode_RoundTrips()
    {
        const string path = "/srv/it's \"ü\" 録音.wav";
        var store = Memory();

        await store.CreateAsync("a", path);

        Assert.Equal(path, (await store.GetAsync("a"))!.SourcePath);
    }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("ar-SA")]
    public async Task Timestamps_RoundTripUnderNonInvariantCulture(string culture)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(culture);
            var store = Memory();

            await store.CreateAsync("a", "p");
            var job = await store.GetAsync("a");

            Assert.NotNull(job);
            Assert.Equal(TimeSpan.Zero, job.UpdatedAt.Offset);
            Assert.Equal(TimeSpan.Zero, job.CreatedAt.Offset);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public async Task Duration_RoundTripsUnderCommaDecimalCulture()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            var store = Memory();
            await store.CreateAsync("a", "p");

            await store.MarkCompletedAsync("a", 8000, 1, 1.5);

            Assert.Equal(1.5, (await store.GetAsync("a"))!.DurationSeconds);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public async Task Dispose_ThenUse_ThrowsObjectDisposed()
    {
        var store = new JobStore("Data Source=:memory:");
        store.Dispose();

        // Expected: ObjectDisposedException, from the disposed SemaphoreSlim taken by GetAsync.
        // InvalidOperationException is accepted in case the connection's own check fires first.
        var ex = await Record.ExceptionAsync(() => store.GetAsync("a"));
        Assert.True(ex is ObjectDisposedException or InvalidOperationException, $"Unexpected: {ex?.GetType()}");
    }
}
