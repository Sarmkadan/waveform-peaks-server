namespace WaveformPeaks.Tests;

public sealed class PeakGeneratorTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "peakgen-tests-" + Guid.NewGuid().ToString("N"));

    public PeakGeneratorTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private string WriteTemp(string name, byte[] bytes)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public void FromWav_ThreeLevels_HaveDoublingSamplesPerPixelAndHalvingPixelCounts()
    {
        var wav = TestAudio.Wav16(TestAudio.Sine(4000, 1, 440, 8000), 1, 8000);
        var options = new PeakGenerationOptions { BaseSamplesPerPixel = 100, Levels = 3 };

        var pyramid = PeakGenerator.FromWav(new MemoryStream(wav), options);

        Assert.Equal(3, pyramid.Levels.Count);
        Assert.Equal(new[] { 100, 200, 400 }, pyramid.Levels.Select(l => l.SamplesPerPixel));
        Assert.Equal(new[] { 40, 20, 10 }, pyramid.Levels.Select(l => l.Length));
        Assert.Equal(4000, pyramid.TotalFrames);
        Assert.All(pyramid.Levels, l => Assert.Equal(16, l.Bits));
    }

    [Fact]
    public void FromWav_Bits8_EveryLevelIsConvertedWithToBits()
    {
        var samples = TestAudio.Sine(4000, 1, 440, 8000, amplitude: 0.9);
        var wav = TestAudio.Wav16(samples, 1, 8000);
        var options16 = new PeakGenerationOptions { BaseSamplesPerPixel = 100, Levels = 3 };
        var options8 = new PeakGenerationOptions { BaseSamplesPerPixel = 100, Levels = 3, Bits = 8 };

        var reference = PeakGenerator.FromWav(new MemoryStream(wav), options16);
        var pyramid = PeakGenerator.FromWav(new MemoryStream(wav), options8);

        Assert.Equal(reference.Levels.Count, pyramid.Levels.Count);
        for (var i = 0; i < reference.Levels.Count; i++)
        {
            Assert.Equal(8, pyramid.Levels[i].Bits);
            Assert.Equal(reference.Levels[i].ToBits(8).Data, pyramid.Levels[i].Data);
            Assert.Equal(reference.Levels[i].SamplesPerPixel, pyramid.Levels[i].SamplesPerPixel);
        }

        Assert.Equal(reference.TotalFrames, pyramid.TotalFrames);
    }

    [Fact]
    public void FromWav_LevelsOne_ReturnsSingleLevel()
    {
        var wav = TestAudio.Wav16(TestAudio.Sine(4000, 1, 440, 8000), 1, 8000);
        var options = new PeakGenerationOptions { BaseSamplesPerPixel = 100, Levels = 1 };

        var pyramid = PeakGenerator.FromWav(new MemoryStream(wav), options);

        Assert.Single(pyramid.Levels);
        Assert.Equal(100, pyramid.Base.SamplesPerPixel);
    }

    [Fact]
    public void FromWav_LevelsExceedPixelCount_StopsAtOnePixelLevel()
    {
        // 4000 frames at 1000 samples per pixel gives 4 pixels: 4 -> 2 -> 1, then reduction stops.
        var wav = TestAudio.Wav16(TestAudio.Sine(4000, 1, 440, 8000), 1, 8000);
        var options = new PeakGenerationOptions { BaseSamplesPerPixel = 1000, Levels = 100 };

        var pyramid = PeakGenerator.FromWav(new MemoryStream(wav), options);

        Assert.Equal(3, pyramid.Levels.Count);
        Assert.Equal(new[] { 4, 2, 1 }, pyramid.Levels.Select(l => l.Length));
        Assert.Equal(1, pyramid.Levels[^1].Length);
    }

    [Fact]
    public void FromWav_EmptyDataChunk_ThrowsNoSamples()
    {
        var wav = TestAudio.Wav16(Array.Empty<short>(), 1, 8000);

        var ex = Assert.Throws<InvalidDataException>(() => PeakGenerator.FromWav(new MemoryStream(wav), new PeakGenerationOptions()));

        Assert.Equal("The audio contains no samples.", ex.Message);
    }

    [Fact]
    public async Task FromFileAsync_NonWavWithoutFfmpeg_ThrowsNotSupported()
    {
        var path = WriteTemp("x.mp3", [0x49, 0x44, 0x33, 0x04, 0x00, 0x00, 0xFF, 0xFB, 0x90, 0x64, 0x00, 0x01]);

        var ex = await Assert.ThrowsAsync<NotSupportedException>(() => PeakGenerator.FromFileAsync(path, new PeakGenerationOptions()));

        Assert.Contains(".mp3", ex.Message);
    }

    [Fact]
    public async Task FromFileAsync_NonWavWithWhitespaceFfmpegPath_ThrowsNotSupported()
    {
        var path = WriteTemp("x.mp3", [0x49, 0x44, 0x33, 0x04, 0x00, 0x00, 0xFF, 0xFB, 0x90, 0x64, 0x00, 0x01]);
        var options = new PeakGenerationOptions { FfmpegPath = "   " };

        var ex = await Assert.ThrowsAsync<NotSupportedException>(() => PeakGenerator.FromFileAsync(path, options));

        Assert.Contains(".mp3", ex.Message);
    }

    [Fact]
    public async Task FromFileAsync_UppercaseWavExtension_DecodesNatively()
    {
        var wav = TestAudio.Wav16(TestAudio.Sine(4000, 1, 440, 8000), 1, 8000);
        var path = WriteTemp("UPPER.WAV", wav);

        var pyramid = await PeakGenerator.FromFileAsync(path, new PeakGenerationOptions { BaseSamplesPerPixel = 100, Levels = 2 });

        Assert.Equal(2, pyramid.Levels.Count);
        Assert.Equal(4000, pyramid.TotalFrames);
    }

    [Fact]
    public async Task FromFileAsync_PreCancelledToken_ThrowsOperationCanceled()
    {
        var wav = TestAudio.Wav16(TestAudio.Sine(4000, 1, 440, 8000), 1, 8000);
        var path = WriteTemp("valid.wav", wav);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PeakGenerator.FromFileAsync(path, new PeakGenerationOptions(), cts.Token));
    }
}
