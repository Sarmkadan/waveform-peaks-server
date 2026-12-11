using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using WaveformPeaks.Server;

namespace WaveformPeaks.Tests;

public sealed class GenerationWorkerTests
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    private static byte[] SampleWav() => TestAudio.Wav16(TestAudio.Sine(8000 * 2, 2, 220, 8000), 2, 8000);

    [Fact]
    public async Task MaxConcurrency_TwoWithSixUploads_PeakConcurrencyIsTwoAndAllComplete()
    {
        var probe = new ProbePeakSource(reachAt: 2, held: true);
        using var template = new WaveformApiFactory();
        using var factory = template.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Waveform:MaxConcurrency", "2");
            builder.ConfigureTestServices(services => services.AddSingleton<IPeakSource>(probe));
        });
        var client = factory.CreateClient();

        var ids = new List<string>();
        for (var i = 0; i < 6; i++)
        {
            ids.Add(await UploadAsync(client, SampleWav()));
        }

        // Two generations block on the probe; the other four jobs must wait for a slot.
        try
        {
            await probe.Reached.WaitAsync(TimeSpan.FromSeconds(3));
            await Task.Delay(100);
            Assert.Equal(2, probe.Started);
        }
        finally
        {
            // Let blocked jobs finish even when an assertion fails, so host shutdown does not wait on them.
            probe.Release();
        }

        foreach (var id in ids)
        {
            Assert.Equal("completed", (await WaitAsync(client, id)).Status);
        }

        Assert.Equal(6, probe.Completed);
        Assert.Equal(2, probe.PeakConcurrency);
    }

    [Fact]
    public async Task JobsInsertedBeforeStart_AreGeneratedWhenHostStarts()
    {
        var connectionString = $"Data Source=file:wps-restart-{Guid.NewGuid():N}?mode=memory&cache=shared";
        using var template = new WaveformApiFactory { ConnectionString = connectionString };
        Directory.CreateDirectory(template.DataDirectory);

        // Keeps the shared in-memory database alive while no host is running.
        using var keepAlive = new SqliteConnection(connectionString);
        keepAlive.Open();

        var source = Path.Combine(template.DataDirectory, "queued.wav");
        await File.WriteAllBytesAsync(source, SampleWav());
        await using (var seed = new JobStore(connectionString))
        {
            await seed.CreateAsync("queued-a", source);
            await seed.CreateAsync("queued-b", source);
            await seed.CreateAsync("was-running", source);
            await seed.MarkRunningAsync("was-running");
        }

        var probe = new ProbePeakSource(reachAt: int.MaxValue, held: false);
        using var factory = template.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton<IPeakSource>(probe)));
        var client = factory.CreateClient();

        foreach (var id in new[] { "queued-a", "queued-b", "was-running" })
        {
            Assert.Equal("completed", (await WaitAsync(client, id)).Status);
        }

        Assert.Equal(3, probe.Completed);
    }

    private static async Task<string> UploadAsync(HttpClient client, byte[] wav)
    {
        using var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(wav);
        content.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(content, "file", "tone.wav");
        var res = await client.PostAsync("/audio", form);
        Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
        var job = await res.Content.ReadFromJsonAsync<JobResponse>(_json);
        return job!.Id;
    }

    private static async Task<JobResponse> WaitAsync(HttpClient client, string id)
    {
        for (var i = 0; i < 100; i++)
        {
            var job = await client.GetFromJsonAsync<JobResponse>($"/audio/{id}/status", _json);
            if (job!.Status is "completed" or "failed")
            {
                return job;
            }

            await Task.Delay(25);
        }

        throw new TimeoutException($"Job {id} did not finish.");
    }
}

/// <summary>
/// Fake peak source that records how many generations overlap. Each call waits on a gate until <see cref="Release"/>
/// is called, unless the source was created without holding.
/// </summary>
internal sealed class ProbePeakSource : IPeakSource
{
    private readonly object _gate = new();
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly int _reachAt;
    private readonly PeakPyramid _pyramid = PeakGenerator.FromWav(
        new MemoryStream(TestAudio.Wav16(TestAudio.Sine(8000 * 2, 2, 220, 8000), 2, 8000)),
        new PeakGenerationOptions { BaseSamplesPerPixel = 64, Levels = 4 });
    private int _active;
    private int _started;
    private int _completed;
    private int _peak;

    public ProbePeakSource(int reachAt, bool held)
    {
        _reachAt = reachAt;
        if (!held)
        {
            _release.SetResult();
        }
    }

    /// <summary>Completes when the number of started generations reaches the threshold given at construction.</summary>
    public Task Reached => _reached.Task;

    public int Started
    {
        get { lock (_gate) { return _started; } }
    }

    public int Completed
    {
        get { lock (_gate) { return _completed; } }
    }

    public int PeakConcurrency
    {
        get { lock (_gate) { return _peak; } }
    }

    public void Release() => _release.TrySetResult();

    public async Task<PeakPyramid> GenerateAsync(string path, PeakGenerationOptions options, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _active++;
            _started++;
            _peak = Math.Max(_peak, _active);
            if (_started == _reachAt)
            {
                _reached.TrySetResult();
            }
        }

        try
        {
            await _release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            lock (_gate)
            {
                _completed++;
            }

            return _pyramid;
        }
        finally
        {
            lock (_gate)
            {
                _active--;
            }
        }
    }
}
