using System.Diagnostics;
using System.Runtime.Versioning;

namespace WaveformPeaks.Tests;

public class FfmpegHardeningTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ffmpeg-hardening-" + Guid.NewGuid().ToString("N"));

    public FfmpegHardeningTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // Best effort cleanup of temp files.
        }

        GC.SuppressFinalize(this);
    }

    [UnsupportedOSPlatform("windows")]
    private string WriteFakeFfmpeg(string body)
    {
        var script = Path.Combine(_dir, "fake-ffmpeg.sh");
        File.WriteAllText(script, "#!/bin/sh\n" + body + "\n");
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return script;
    }

    private string WriteInput()
    {
        var input = Path.Combine(_dir, "clip.mp3");
        File.WriteAllText(input, "not audio");
        return input;
    }

    private static PeakGenerationOptions Options(string ffmpeg, TimeSpan? timeout = null) =>
        new() { FfmpegPath = ffmpeg, FfmpegTimeout = timeout };

    [Fact]
    public async Task Timeout_KillsProcessAndFails()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var ffmpeg = WriteFakeFfmpeg("sleep 30");
        var input = WriteInput();

        var stopwatch = Stopwatch.StartNew();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            PeakGenerator.FromFileAsync(input, Options(ffmpeg, TimeSpan.FromMilliseconds(300))));
        stopwatch.Stop();

        Assert.Contains("timed out", ex.Message);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5), $"Took {stopwatch.Elapsed}.");
    }

    [Fact]
    public async Task Stderr_IsTruncatedTo2000Chars()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var ffmpeg = WriteFakeFfmpeg("printf '%10000s' '' | tr ' ' x >&2\nexit 1");
        var input = WriteInput();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            PeakGenerator.FromFileAsync(input, Options(ffmpeg)));

        Assert.True(ex.Message.Length <= 2100, $"Message length was {ex.Message.Length}.");
    }

    [Fact]
    public async Task Stderr_DoesNotLeakDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var ffmpeg = WriteFakeFfmpeg("echo \"$5: boom\" >&2\nexit 1");
        var input = WriteInput();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            PeakGenerator.FromFileAsync(input, Options(ffmpeg)));

        Assert.Contains("clip.mp3: boom", ex.Message);
        Assert.DoesNotContain(_dir, ex.Message);
    }

    [Fact]
    public async Task CallerCancellation_StillThrowsOperationCanceled()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var ffmpeg = WriteFakeFfmpeg("sleep 30");
        var input = WriteInput();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        var ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            PeakGenerator.FromFileAsync(input, Options(ffmpeg, TimeSpan.FromMinutes(5)), cts.Token));

        Assert.IsNotType<InvalidOperationException>(ex);
    }
}
