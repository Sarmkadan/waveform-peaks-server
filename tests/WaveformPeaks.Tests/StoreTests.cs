namespace WaveformPeaks.Tests;

public sealed class StoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "wps-store-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private static PeakPyramid Pyramid(double amplitude)
    {
        var b = new PeakBuilder(8000, 1, 16);
        b.AddSamples(TestAudio.Sine(1024, 1, 100, 8000, amplitude));
        return b.BuildPyramid(4);
    }

    public static TheoryData<string> Kinds => new() { "fs", "mem" };

    private IPeakStore Create(string kind) => kind == "fs" ? new FileSystemPeakStore(_dir) : new InMemoryPeakStore();

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task SaveLoad_RoundTripsAllLevels(string kind)
    {
        var store = Create(kind);
        var p = Pyramid(0.5);
        await store.SaveAsync("abc", p);
        var loaded = await store.LoadAsync("abc");

        Assert.NotNull(loaded);
        Assert.Equal(p.Levels.Select(l => l.SamplesPerPixel), loaded.Levels.Select(l => l.SamplesPerPixel));
        Assert.Equal(p.Levels[^1].Data, loaded.Levels[^1].Data);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Save_Twice_ReplacesAndDeleteRemoves(string kind)
    {
        var store = Create(kind);
        await store.SaveAsync("x", Pyramid(0.1));
        var second = Pyramid(0.9);
        await store.SaveAsync("x", second);

        Assert.Equal(second.Base.Data, (await store.LoadAsync("x"))!.Base.Data);
        Assert.True(await store.DeleteAsync("x"));
        Assert.Null(await store.LoadAsync("x"));
        Assert.False(await store.DeleteAsync("x"));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task InvalidId_IsRejected(string kind)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Create(kind).LoadAsync("../etc"));
    }

    [Fact]
    public async Task FileSystem_WritesStandardDatFilesPerLevel()
    {
        var store = new FileSystemPeakStore(_dir);
        await store.SaveAsync("id1", Pyramid(0.5));
        var bytes = await File.ReadAllBytesAsync(store.GetLevelPath("id1", 32));
        var level = PeakFile.Parse(bytes);
        Assert.Equal(32, level.SamplesPerPixel);
        Assert.Empty(Directory.GetDirectories(_dir, ".*"));
    }
}
