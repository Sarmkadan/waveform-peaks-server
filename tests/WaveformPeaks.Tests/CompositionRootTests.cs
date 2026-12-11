using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using WaveformPeaks.Server;

namespace WaveformPeaks.Tests;

public sealed class CompositionRootTests : IDisposable
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wps-composition-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static byte[] SampleWav() => TestAudio.Wav16(TestAudio.Sine(8000 * 2, 2, 220, 8000), 2, 8000);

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
        for (var i = 0; i < 200; i++)
        {
            var job = await client.GetFromJsonAsync<JobResponse>($"/audio/{id}/status", _json);
            if (job!.Status is "completed" or "failed")
            {
                return job;
            }

            await Task.Delay(25);
        }

        throw new TimeoutException("Job did not finish.");
    }

    private sealed class CompositionFactory : WebApplicationFactory<Program>
    {
        public required string DataDirectory { get; init; }

        public string? Store { get; init; }

        public string? ConnectionString { get; init; }

        public string? MaxConcurrency { get; init; }

        /// <summary>When true, the startup options validator is removed so out-of-range values reach the composition root.</summary>
        public bool SkipOptionsValidation { get; init; }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("Waveform:DataDirectory", DataDirectory);
            builder.UseSetting("Waveform:AllowedPathRoots:0", DataDirectory);
            builder.UseSetting("Waveform:Generation:BaseSamplesPerPixel", "64");
            builder.UseSetting("Waveform:Generation:Levels", "4");
            if (Store is not null)
            {
                builder.UseSetting("Waveform:Store", Store);
            }

            if (ConnectionString is not null)
            {
                builder.UseSetting("Waveform:ConnectionString", ConnectionString);
            }

            if (MaxConcurrency is not null)
            {
                builder.UseSetting("Waveform:MaxConcurrency", MaxConcurrency);
            }

            if (SkipOptionsValidation)
            {
                builder.ConfigureTestServices(services => services.RemoveAll<IValidateOptions<WaveformServerOptions>>());
            }
        }
    }

    [Fact]
    public void MemoryStore_LowerCase_ResolvesInMemoryPeakStore()
    {
        using var factory = new CompositionFactory { DataDirectory = _root, Store = "memory" };
        using var scope = factory.Services.CreateScope();

        Assert.IsType<InMemoryPeakStore>(scope.ServiceProvider.GetRequiredService<IPeakStore>());
    }

    [Fact]
    public async Task FileSystemStore_DefaultConnectionString_WritesJobsDbUploadAndPeakFiles()
    {
        using var factory = new CompositionFactory { DataDirectory = _root, Store = "FileSystem" };
        var client = factory.CreateClient();
        var id = await UploadAsync(client, SampleWav());
        var job = await WaitAsync(client, id);

        Assert.Equal("completed", job.Status);
        Assert.True(File.Exists(Path.Combine(_root, "jobs.db")));
        Assert.True(File.Exists(Path.Combine(_root, "uploads", id + ".wav")));

        var datPath = Path.Combine(_root, "peaks", id, "64.dat");
        Assert.True(File.Exists(datPath));
        var peaks = PeakFile.Parse(File.ReadAllBytes(datPath));
        Assert.Equal(64, peaks.SamplesPerPixel);
        Assert.Equal(2, peaks.Channels);
        Assert.Equal(8000, peaks.SampleRate);
    }

    [Fact]
    public async Task SecondHostOnSameDirectory_ReturnsCompletedJobAndIdenticalPeaks()
    {
        string id;
        byte[] firstBytes;
        using (var first = new CompositionFactory { DataDirectory = _root })
        {
            var client = first.CreateClient();
            id = await UploadAsync(client, SampleWav());
            Assert.Equal("completed", (await WaitAsync(client, id)).Status);
            firstBytes = await client.GetByteArrayAsync($"/audio/{id}/peaks.dat");
        }

        using var second = new CompositionFactory { DataDirectory = _root };
        var restarted = second.CreateClient();
        var job = await WaitAsync(restarted, id);

        Assert.Equal("completed", job.Status);
        Assert.Equal(firstBytes, await restarted.GetByteArrayAsync($"/audio/{id}/peaks.dat"));
    }

    [Fact]
    public async Task MaxConcurrencyZero_UploadStillCompletes()
    {
        using var factory = new CompositionFactory { DataDirectory = _root, MaxConcurrency = "0", SkipOptionsValidation = true };
        var client = factory.CreateClient();
        var id = await UploadAsync(client, SampleWav());

        Assert.Equal("completed", (await WaitAsync(client, id)).Status);
    }

    [Fact]
    public void UnknownStoreValue_FallsBackToFileSystemStore_PinnedUntilValidationLands()
    {
        using var factory = new CompositionFactory { DataDirectory = _root, Store = "Redis", SkipOptionsValidation = true };
        using var scope = factory.Services.CreateScope();

        Assert.IsType<FileSystemPeakStore>(scope.ServiceProvider.GetRequiredService<IPeakStore>());
    }
}
