namespace WaveformPeaks.Tests;

public class WavSniffingTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "wps-sniff-" + Guid.NewGuid().ToString("N"));

    public WavSniffingTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private string WriteFile(string name, byte[] bytes)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static PeakGenerationOptions NoFfmpeg() => new() { BaseSamplesPerPixel = 64, Levels = 2 };

    [Fact]
    public async Task FromFile_WavContentWithMp3Extension_UsesNativeDecoder()
    {
        var wav = TestAudio.Wav16(TestAudio.Sine(8000, 1, 220, 8000), 1, 8000);
        var path = WriteFile("x.mp3", wav);

        var pyramid = await PeakGenerator.FromFileAsync(path, NoFfmpeg());

        Assert.Equal(8000, pyramid.SampleRate);
        Assert.Equal(125, pyramid.Base.Length);
    }

    [Fact]
    public async Task FromFile_WavContentWithoutExtension_Works()
    {
        var wav = TestAudio.Wav16(TestAudio.Sine(8000, 1, 220, 8000), 1, 8000);
        var path = WriteFile("blob", wav);

        var pyramid = await PeakGenerator.FromFileAsync(path, NoFfmpeg());

        Assert.Equal(8000, pyramid.SampleRate);
        Assert.Equal(125, pyramid.Base.Length);
    }

    [Fact]
    public async Task FromFile_NonWavContentNamedWav_NoFfmpeg_ThrowsNotSupported()
    {
        var path = WriteFile("fake.wav", Enumerable.Repeat((byte)0x41, 100).ToArray());

        await Assert.ThrowsAsync<NotSupportedException>(() => PeakGenerator.FromFileAsync(path, NoFfmpeg()));
    }

    [Fact]
    public async Task FromFile_NonWavContentNamedWav_WithFfmpeg_GoesToFfmpeg()
    {
        var path = WriteFile("fake.wav", Enumerable.Repeat((byte)0x41, 100).ToArray());
        var options = NoFfmpeg();
        options.FfmpegPath = "/nonexistent/ffmpeg-binary";

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => PeakGenerator.FromFileAsync(path, options));
        Assert.IsType<System.ComponentModel.Win32Exception>(ex.InnerException);
    }

    [Fact]
    public async Task FromFile_ShorterThan12Bytes_IsNotWav()
    {
        var path = WriteFile("tiny.wav", "RIFF!"u8.ToArray());

        await Assert.ThrowsAsync<NotSupportedException>(() => PeakGenerator.FromFileAsync(path, NoFfmpeg()));
    }
}
