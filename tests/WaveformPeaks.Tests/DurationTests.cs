namespace WaveformPeaks.Tests;

public sealed class DurationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "wps-duration-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private static PeakPyramid FromWav(int frames, int bits = 16)
    {
        var wav = TestAudio.Wav16(TestAudio.Sine(frames, 1, 220, 44100), 1, 44100);
        return PeakGenerator.FromWav(new MemoryStream(wav), new PeakGenerationOptions { BaseSamplesPerPixel = 256, Bits = bits });
    }

    [Theory]
    [InlineData(44100)]
    [InlineData(1)]
    public void FromWav_DurationIsExactFrameCount(int frames)
    {
        var pyramid = FromWav(frames);

        Assert.Equal(frames, pyramid.TotalFrames);
        Assert.Equal((double)frames / 44100, new TileIndex(pyramid).DurationSeconds, 1e-9);
    }

    [Fact]
    public void FromWav_OneSecond_At8Bits_StillExact()
    {
        var pyramid = FromWav(44100, bits: 8);

        Assert.Equal(8, pyramid.Base.Bits);
        Assert.Equal(44100, pyramid.TotalFrames);
        Assert.Equal(1.0, new TileIndex(pyramid).DurationSeconds, 1e-9);
    }

    [Fact]
    public async Task PyramidWithoutFrameCount_FallsBackToPixelUpperBound()
    {
        var exact = FromWav(44100);
        var withoutCount = new PeakPyramid(exact.Levels);
        Assert.Null(withoutCount.TotalFrames);

        var fileStore = new FileSystemPeakStore(_dir);
        await fileStore.SaveAsync("fs", withoutCount);
        var fromFile = await fileStore.LoadAsync("fs");
        var memStore = new InMemoryPeakStore();
        await memStore.SaveAsync("mem", withoutCount);
        var fromMemory = await memStore.LoadAsync("mem");

        foreach (var loaded in new[] { fromFile!, fromMemory! })
        {
            Assert.Null(loaded.TotalFrames);
            Assert.Equal(173, loaded.Base.Length);
            var pixelBound = (double)loaded.Base.Length * loaded.Base.SamplesPerPixel / loaded.SampleRate;
            Assert.Equal(pixelBound, new TileIndex(loaded).DurationSeconds, 1e-9);
            Assert.True(new TileIndex(loaded).DurationSeconds >= 1.0);
        }
    }
}
