namespace WaveformPeaks.Tests;

public sealed class JobStoreTests : IDisposable
{
    private readonly JobStore _store = new("Data Source=:memory:");

    public void Dispose() => _store.Dispose();

    [Fact]
    public async Task Create_ThenGet_ReturnsQueued()
    {
        await _store.CreateAsync("a", "/tmp/a.wav");
        var job = await _store.GetAsync("a");
        Assert.NotNull(job);
        Assert.Equal(JobStatus.Queued, job.Status);
        Assert.Equal("/tmp/a.wav", job.SourcePath);
        Assert.Null(job.SampleRate);
    }

    [Fact]
    public async Task Lifecycle_UpdatesStatusAndMetadata()
    {
        await _store.CreateAsync("a", "p");
        await _store.MarkRunningAsync("a");
        Assert.Equal(JobStatus.Running, (await _store.GetAsync("a"))!.Status);
        await _store.MarkCompletedAsync("a", 44100, 2, 12.5);
        var job = await _store.GetAsync("a");
        Assert.Equal(JobStatus.Completed, job!.Status);
        Assert.Equal(44100, job.SampleRate);
        Assert.Equal(2, job.Channels);
        Assert.Equal(12.5, job.DurationSeconds);
    }

    [Fact]
    public async Task ListUnfinished_ReturnsQueuedAndRunningOnly()
    {
        await _store.CreateAsync("q", "p");
        await _store.CreateAsync("r", "p");
        await _store.CreateAsync("f", "p");
        await _store.MarkRunningAsync("r");
        await _store.MarkFailedAsync("f", "boom");

        var ids = (await _store.ListUnfinishedAsync()).Select(j => j.Id).Order().ToArray();
        Assert.Equal(new[] { "q", "r" }, ids);
        Assert.Equal("boom", (await _store.GetAsync("f"))!.Error);
    }

    [Fact]
    public async Task Get_Unknown_ReturnsNull()
    {
        Assert.Null(await _store.GetAsync("missing"));
    }
}
