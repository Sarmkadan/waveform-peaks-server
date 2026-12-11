namespace WaveformPeaks.Tests;

public sealed class FileSystemStoreSafetyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wps-safety-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static PeakPyramid Pyramid()
    {
        var b = new PeakBuilder(8000, 1, 16);
        b.AddSamples(TestAudio.Sine(4000, 1, 100, 8000));
        return b.BuildPyramid(3);
    }

    [Fact]
    public async Task Save_CancelledToken_LeavesNoStagingDirectory()
    {
        var store = new FileSystemPeakStore(_root);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.SaveAsync("abc", Pyramid(), cts.Token));

        Assert.Empty(Directory.GetFileSystemEntries(_root));
    }

    [Fact]
    public async Task Save_ConcurrentSameId_AllSucceed()
    {
        var store = new FileSystemPeakStore(_root);
        var pyramid = Pyramid();

        var saves = Enumerable.Range(0, 24).Select(_ => store.SaveAsync("same", pyramid));
        await Task.WhenAll(saves);

        var loaded = await store.LoadAsync("same");
        Assert.NotNull(loaded);
        Assert.Equal(3, loaded.Levels.Count);
        var entries = Directory.GetFileSystemEntries(_root);
        Assert.Single(entries);
        Assert.Equal("same", Path.GetFileName(entries[0]));
    }

    [Fact]
    public void Constructor_RemovesStaleStagingDirectories()
    {
        var stale = Path.Combine(_root, ".abc.0123.tmp");
        Directory.CreateDirectory(stale);
        File.WriteAllBytes(Path.Combine(stale, "16.dat"), [1, 2, 3]);

        _ = new FileSystemPeakStore(_root);

        Assert.False(Directory.Exists(stale));
    }

    [Fact]
    public async Task Constructor_RestoresOrphanedOldDirectory()
    {
        await new FileSystemPeakStore(_root).SaveAsync("ep1", Pyramid());
        Directory.Move(Path.Combine(_root, "ep1"), Path.Combine(_root, "ep1.deadbeef.old"));

        var store = new FileSystemPeakStore(_root);

        Assert.NotNull(await store.LoadAsync("ep1"));
        Assert.Empty(Directory.GetDirectories(_root, "*.old"));
    }

    [Fact]
    public async Task Constructor_DeletesOldDirectoryWhenTargetExists()
    {
        await new FileSystemPeakStore(_root).SaveAsync("ep1", Pyramid());
        var old = Path.Combine(_root, "ep1.deadbeef.old");
        Directory.CreateDirectory(old);
        File.WriteAllBytes(Path.Combine(old, "16.dat"), [1, 2, 3]);

        _ = new FileSystemPeakStore(_root);

        var names = Directory.GetFileSystemEntries(_root).Select(p => Path.GetFileName(p)).ToArray();
        Assert.Equal(new[] { "ep1" }, names);
    }
}
