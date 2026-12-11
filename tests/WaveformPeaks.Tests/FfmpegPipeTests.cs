using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using WaveformPeaks.Server;

namespace WaveformPeaks.Tests;

public class FfmpegPipeTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ffmpeg-pipe-" + Guid.NewGuid().ToString("N"));

    public FfmpegPipeTests()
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

    private static PeakGenerationOptions GenOptions(string ffmpeg, TimeSpan? timeout = null) =>
        new() { FfmpegPath = ffmpeg, FfmpegTimeout = timeout };

    [Fact]
    public async Task StreamedWav_ProducesSamePyramidAsFromWav()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var wav = TestAudio.Wav16(TestAudio.Sine(44100 * 2, 2, 440, 44100), 2, 44100, streamingSize: true);
        var wavPath = Path.Combine(_dir, "stream.wav");
        File.WriteAllBytes(wavPath, wav);
        var ffmpeg = WriteFakeFfmpeg($"cat '{wavPath}'");
        var input = WriteInput();

        var options = GenOptions(ffmpeg, TimeSpan.FromSeconds(30));
        var actual = await PeakGenerator.FromFileAsync(input, options);
        var expected = PeakGenerator.FromWav(new MemoryStream(wav), options);

        Assert.Equal(expected.Levels.Count, actual.Levels.Count);
        Assert.Equal(expected.TotalFrames, actual.TotalFrames);
        for (var i = 0; i < expected.Levels.Count; i++)
        {
            Assert.Equal(expected.Levels[i].SamplesPerPixel, actual.Levels[i].SamplesPerPixel);
            Assert.Equal(expected.Levels[i].SampleRate, actual.Levels[i].SampleRate);
            Assert.Equal(expected.Levels[i].Channels, actual.Levels[i].Channels);
            Assert.Equal(expected.Levels[i].Data, actual.Levels[i].Data);
        }
    }

    [Fact]
    public async Task NonZeroExit_ThrowsWithStderrText()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var ffmpeg = WriteFakeFfmpeg("echo 'decoder exploded' >&2\nexit 1");
        var input = WriteInput();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            PeakGenerator.FromFileAsync(input, GenOptions(ffmpeg, TimeSpan.FromSeconds(30))));

        Assert.Contains("decoder exploded", ex.Message);
        Assert.Contains("exit 1", ex.Message);
    }

    [Fact]
    public async Task DecodeErrorWithLargeStdout_FailsWithoutWaitingForTimeout()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        // The error is reported before any output, then ffmpeg keeps writing garbage. The writer must not block
        // on a stdout pipe nobody reads.
        var ffmpeg = WriteFakeFfmpeg("echo 'bad stream' >&2\nhead -c 20000000 /dev/zero\nexit 1");
        var input = WriteInput();

        var stopwatch = Stopwatch.StartNew();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            PeakGenerator.FromFileAsync(input, GenOptions(ffmpeg, TimeSpan.FromSeconds(30))));
        stopwatch.Stop();

        Assert.Contains("bad stream", ex.Message);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"Took {stopwatch.Elapsed}.");
    }

    [Fact]
    public async Task Cancellation_KillsSleepingProcessWithin1Second()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var ffmpeg = WriteFakeFfmpeg("sleep 30");
        var input = WriteInput();
        using var cts = new CancellationTokenSource();

        var pending = PeakGenerator.FromFileAsync(input, GenOptions(ffmpeg, TimeSpan.FromMinutes(5)), cts.Token);
        await Task.Delay(200);

        var stopwatch = Stopwatch.StartNew();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        stopwatch.Stop();

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(1), $"Took {stopwatch.Elapsed}.");
    }

    [Fact]
    public async Task MissingFfmpeg_FailsJobAndWorkerKeepsProcessing()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var missing = Path.Combine(_dir, "no-such-ffmpeg");
        var input = WriteInput();
        var wavPath = Path.Combine(_dir, "ok.wav");
        File.WriteAllBytes(wavPath, TestAudio.Wav16(TestAudio.Sine(4410, 1, 440, 44100), 1, 44100));

        var server = new WaveformServerOptions
        {
            DataDirectory = _dir,
            AllowedPathRoots = [_dir],
            MaxConcurrency = 1,
            Generation = GenOptions(missing, TimeSpan.FromSeconds(30)),
        };
        await using var jobs = new JobStore("Data Source=:memory:");
        var queue = new GenerationChannel();
        var store = new InMemoryPeakStore();
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = new PeakCache(memory, store);
        using var worker = new GenerationWorker(queue, jobs, store, cache, new FilePeakSource(), Options.Create(server), NullLogger<GenerationWorker>.Instance);

        const string failedId = "failed-job";
        const string okId = "ok-job";
        await jobs.CreateAsync(failedId, input);
        await jobs.CreateAsync(okId, wavPath);

        await worker.StartAsync(CancellationToken.None);
        try
        {
            queue.Enqueue(failedId);
            var failed = await WaitForTerminalAsync(jobs, failedId);
            Assert.Equal(JobStatus.Failed, failed.Status);
            Assert.Contains("Failed to start ffmpeg", failed.Error);

            // The worker must survive the failure and keep processing later jobs.
            queue.Enqueue(okId);
            var ok = await WaitForTerminalAsync(jobs, okId);
            Assert.Equal(JobStatus.Completed, ok.Status);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    private static async Task<AudioJob> WaitForTerminalAsync(JobStore jobs, string id)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(20);
        while (true)
        {
            var job = await jobs.GetAsync(id);
            if (job is { Status: JobStatus.Completed or JobStatus.Failed })
            {
                return job;
            }

            if (DateTimeOffset.UtcNow > deadline)
            {
                throw new TimeoutException($"Job {id} did not finish; last status {job?.Status}.");
            }

            await Task.Delay(25);
        }
    }
}
