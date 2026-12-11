using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;
using WaveformPeaks.Server;

namespace WaveformPeaks.Tests;

public sealed class WaveformApiFactory : WebApplicationFactory<Program>
{
    public string DataDirectory { get; } = Path.Combine(Path.GetTempPath(), "wps-api-" + Guid.NewGuid().ToString("N"));

    public string? ApiKey { get; init; }

    public int? CacheMaxAgeSeconds { get; init; }

    public string ConnectionString { get; init; } = "Data Source=:memory:";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Directory.CreateDirectory(DataDirectory);
        builder.UseSetting("Waveform:DataDirectory", DataDirectory);
        builder.UseSetting("Waveform:Store", "Memory");
        builder.UseSetting("Waveform:ConnectionString", ConnectionString);
        builder.UseSetting("Waveform:AllowedPathRoots:0", DataDirectory);
        builder.UseSetting("Waveform:Generation:BaseSamplesPerPixel", "64");
        builder.UseSetting("Waveform:Generation:Levels", "4");
        if (ApiKey is not null)
        {
            builder.UseSetting("Waveform:ApiKey", ApiKey);
        }

        if (CacheMaxAgeSeconds is { } maxAge)
        {
            builder.UseSetting("Waveform:CacheMaxAgeSeconds", maxAge.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && Directory.Exists(DataDirectory))
        {
            Directory.Delete(DataDirectory, recursive: true);
        }
    }
}

public sealed class ApiTests : IClassFixture<WaveformApiFactory>
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);
    private readonly WaveformApiFactory _factory;

    public ApiTests(WaveformApiFactory factory) => _factory = factory;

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

    [Fact]
    public async Task Upload_GeneratesPeaks_StatusCompletedWithMetadata()
    {
        var client = _factory.CreateClient();
        var id = await UploadAsync(client, SampleWav());
        var job = await WaitAsync(client, id);

        Assert.Equal("completed", job.Status);
        Assert.Equal(8000, job.SampleRate);
        Assert.Equal(2, job.Channels);
        Assert.Equal(2.0, job.Duration!.Value, 2);
    }

    [Fact]
    public async Task PeaksDat_MatchesLibraryOutputByteForByte()
    {
        var client = _factory.CreateClient();
        var wav = SampleWav();
        var id = await UploadAsync(client, wav);
        await WaitAsync(client, id);

        var served = await client.GetByteArrayAsync($"/audio/{id}/peaks.dat");
        var expected = PeakFile.ToBytes(PeakGenerator.FromWav(new MemoryStream(wav), new PeakGenerationOptions { BaseSamplesPerPixel = 64, Levels = 4 }).Base);
        Assert.Equal(expected, served);
    }

    [Fact]
    public async Task PeaksDat_SupportsEtagAndRange()
    {
        var client = _factory.CreateClient();
        var id = await UploadAsync(client, SampleWav());
        await WaitAsync(client, id);

        var first = await client.GetAsync($"/audio/{id}/peaks.dat");
        var etag = first.Headers.ETag;
        Assert.NotNull(etag);

        using var conditional = new HttpRequestMessage(HttpMethod.Get, $"/audio/{id}/peaks.dat");
        conditional.Headers.IfNoneMatch.Add(etag);
        Assert.Equal(HttpStatusCode.NotModified, (await client.SendAsync(conditional)).StatusCode);

        using var ranged = new HttpRequestMessage(HttpMethod.Get, $"/audio/{id}/peaks.dat");
        ranged.Headers.Range = new RangeHeaderValue(0, 23);
        var partial = await client.SendAsync(ranged);
        Assert.Equal(HttpStatusCode.PartialContent, partial.StatusCode);
        Assert.Equal(24, (await partial.Content.ReadAsByteArrayAsync()).Length);
    }

    [Fact]
    public async Task PeaksDat_IfRangeWithStaleEtag_ReturnsFullBody()
    {
        var client = _factory.CreateClient();
        var id = await UploadAsync(client, SampleWav());
        await WaitAsync(client, id);

        var full = await client.GetByteArrayAsync($"/audio/{id}/peaks.dat");
        var current = (await client.GetAsync($"/audio/{id}/peaks.dat")).Headers.ETag!;

        using var stale = new HttpRequestMessage(HttpMethod.Get, $"/audio/{id}/peaks.dat");
        stale.Headers.Range = new RangeHeaderValue(0, 23);
        stale.Headers.IfRange = new RangeConditionHeaderValue(EntityTagHeaderValue.Parse("\"stale\""));
        var staleRes = await client.SendAsync(stale);
        Assert.Equal(HttpStatusCode.OK, staleRes.StatusCode);
        Assert.Equal(full, await staleRes.Content.ReadAsByteArrayAsync());

        using var fresh = new HttpRequestMessage(HttpMethod.Get, $"/audio/{id}/peaks.dat");
        fresh.Headers.Range = new RangeHeaderValue(0, 23);
        fresh.Headers.IfRange = new RangeConditionHeaderValue(current);
        Assert.Equal(HttpStatusCode.PartialContent, (await client.SendAsync(fresh)).StatusCode);
    }

    [Fact]
    public async Task Peaks_JsonRangeAndZoom_ReturnsSlice()
    {
        var client = _factory.CreateClient();
        var id = await UploadAsync(client, SampleWav());
        await WaitAsync(client, id);

        var tile = await client.GetFromJsonAsync<PeaksJson>($"/audio/{id}/peaks?start=0.5&end=1.0&zoom=128", _json);
        Assert.NotNull(tile);
        Assert.Equal(128, tile.SamplesPerPixel);
        Assert.Equal(31, tile.Start);
        Assert.Equal(32, tile.Length);
        Assert.Equal(tile.Length * 2 * 2, tile.Data.Length);
    }

    [Fact]
    public async Task Peaks_Binary8Bit_IsValidDatFile()
    {
        var client = _factory.CreateClient();
        var id = await UploadAsync(client, SampleWav());
        await WaitAsync(client, id);

        var res = await client.GetAsync($"/audio/{id}/peaks?format=binary&bits=8&zoom=256");
        Assert.Equal("application/octet-stream", res.Content.Headers.ContentType!.MediaType);
        var level = PeakFile.Parse(await res.Content.ReadAsByteArrayAsync());
        Assert.Equal(8, level.Bits);
        Assert.Equal(256, level.SamplesPerPixel);
        Assert.Equal(63, level.Length);
    }

    [Fact]
    public async Task Peaks_SecondRequestWithEtag_Returns304()
    {
        var client = _factory.CreateClient();
        var id = await UploadAsync(client, SampleWav());
        await WaitAsync(client, id);

        var first = await client.GetAsync($"/audio/{id}/peaks?zoom=64");
        using var req = new HttpRequestMessage(HttpMethod.Get, $"/audio/{id}/peaks?zoom=64");
        req.Headers.IfNoneMatch.Add(first.Headers.ETag!);
        Assert.Equal(HttpStatusCode.NotModified, (await client.SendAsync(req)).StatusCode);
    }

    [Fact]
    public async Task Peaks_IfNoneMatchList_Returns304WithValidators()
    {
        var client = _factory.CreateClient();
        var id = await UploadAsync(client, SampleWav());
        await WaitAsync(client, id);

        var first = await client.GetAsync($"/audio/{id}/peaks?zoom=64");
        var etag = first.Headers.ETag!.ToString();
        using var req = new HttpRequestMessage(HttpMethod.Get, $"/audio/{id}/peaks?zoom=64");
        req.Headers.TryAddWithoutValidation("If-None-Match", $"\"other\", {etag}");
        var res = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.NotModified, res.StatusCode);
        Assert.Equal(etag, res.Headers.ETag!.ToString());
        Assert.Contains("max-age=3600", res.Headers.CacheControl!.ToString());
    }

    [Fact]
    public async Task Peaks_WeakValidator_Returns304_StaleTagReturns200()
    {
        var client = _factory.CreateClient();
        var id = await UploadAsync(client, SampleWav());
        await WaitAsync(client, id);

        var first = await client.GetAsync($"/audio/{id}/peaks?zoom=64");
        var etag = first.Headers.ETag!.ToString();

        using var weak = new HttpRequestMessage(HttpMethod.Get, $"/audio/{id}/peaks?zoom=64");
        weak.Headers.TryAddWithoutValidation("If-None-Match", "W/" + etag);
        var weakRes = await client.SendAsync(weak);
        Assert.Equal(HttpStatusCode.NotModified, weakRes.StatusCode);
        Assert.Equal(etag, weakRes.Headers.ETag!.ToString());
        Assert.Contains("max-age=3600", weakRes.Headers.CacheControl!.ToString());

        using var stale = new HttpRequestMessage(HttpMethod.Get, $"/audio/{id}/peaks?zoom=64");
        stale.Headers.TryAddWithoutValidation("If-None-Match", "\"stale\"");
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(stale)).StatusCode);

        using var any = new HttpRequestMessage(HttpMethod.Get, $"/audio/{id}/peaks?zoom=64");
        any.Headers.TryAddWithoutValidation("If-None-Match", "*");
        Assert.Equal(HttpStatusCode.NotModified, (await client.SendAsync(any)).StatusCode);
    }

    [Fact]
    public void IfNoneMatch_SingleHeaderLine_IsParsedAsList()
    {
        // Kestrel keeps `"a", "b"` as one string; TestHost splits it, so the parser is exercised directly here.
        const string etag = "\"abc-1\"";
        Assert.True(AudioEndpoints.IsNotModified(new StringValues("\"x\", \"abc-1\""), etag));
        Assert.True(AudioEndpoints.IsNotModified(new StringValues("W/\"abc-1\""), etag));
        Assert.True(AudioEndpoints.IsNotModified(new StringValues("*"), etag));
        Assert.False(AudioEndpoints.IsNotModified(new StringValues("\"x\", \"y\""), etag));
        Assert.False(AudioEndpoints.IsNotModified(new StringValues("not a tag"), etag));
    }

    [Fact]
    public async Task RegisterPath_InsideAllowedRoot_Generates()
    {
        var client = _factory.CreateClient();
        var path = Path.Combine(_factory.DataDirectory, "registered.wav");
        await File.WriteAllBytesAsync(path, SampleWav());

        var res = await client.PostAsJsonAsync("/audio", new { path });
        Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
        var job = await res.Content.ReadFromJsonAsync<JobResponse>(_json);
        Assert.Equal("completed", (await WaitAsync(client, job!.Id)).Status);
    }

    [Fact]
    public async Task RegisterPath_OutsideAllowedRoot_IsForbidden()
    {
        var client = _factory.CreateClient();
        var res = await client.PostAsJsonAsync("/audio", new { path = "/etc/passwd" });
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    [Fact]
    public async Task RegisterPath_SymlinkInsideRootPointingOutside_IsForbidden()
    {
        if (OperatingSystem.IsWindows()) { return; }
        var client = _factory.CreateClient();
        var outsideDir = Path.Combine(Path.GetTempPath(), "wps-outside-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outsideDir);
        try
        {
            var outside = Path.Combine(outsideDir, "secret.wav");
            await File.WriteAllBytesAsync(outside, SampleWav());
            var link = Path.Combine(_factory.DataDirectory, "link-" + Guid.NewGuid().ToString("N") + ".wav");
            File.CreateSymbolicLink(link, outside);

            var res = await client.PostAsJsonAsync("/audio", new { path = link });
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        }
        finally
        {
            Directory.Delete(outsideDir, recursive: true);
        }
    }

    [Fact]
    public async Task Worker_SourceSwappedForSymlinkAfterRegistration_JobFails()
    {
        if (OperatingSystem.IsWindows()) { return; }
        var client = _factory.CreateClient();
        var outsideDir = Path.Combine(Path.GetTempPath(), "wps-outside-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outsideDir);
        try
        {
            // Simulates a registered path whose file was replaced by a link out of the roots before generation ran.
            var outside = Path.Combine(outsideDir, "secret.wav");
            await File.WriteAllBytesAsync(outside, SampleWav());
            var link = Path.Combine(_factory.DataDirectory, "swapped-" + Guid.NewGuid().ToString("N") + ".wav");
            File.CreateSymbolicLink(link, outside);

            var id = Guid.NewGuid().ToString("N");
            await _factory.Services.GetRequiredService<JobStore>().CreateAsync(id, link);
            _factory.Services.GetRequiredService<GenerationChannel>().Enqueue(id);

            var job = await WaitAsync(client, id);
            Assert.Equal("failed", job.Status);
            Assert.Equal(HttpStatusCode.Conflict, (await client.GetAsync($"/audio/{id}/peaks")).StatusCode);
        }
        finally
        {
            Directory.Delete(outsideDir, recursive: true);
        }
    }

    [Fact]
    public async Task Upload_CorruptFile_JobFails()
    {
        var client = _factory.CreateClient();
        var id = await UploadAsync(client, new byte[100]);
        var job = await WaitAsync(client, id);
        Assert.Equal("failed", job.Status);
        Assert.False(string.IsNullOrEmpty(job.Error));
        Assert.Equal(HttpStatusCode.Conflict, (await client.GetAsync($"/audio/{id}/peaks")).StatusCode);
    }

    [Fact]
    public async Task Upload_ZeroChannelWav_JobFails()
    {
        var client = _factory.CreateClient();
        var wav = TestAudio.WavRaw(formatTag: 1, bits: 16, channels: 0, sampleRate: 8000, data: new byte[400]);
        var id = await UploadAsync(client, wav);
        var job = await WaitAsync(client, id);
        Assert.Equal("failed", job.Status);
        Assert.Equal(HttpStatusCode.Conflict, (await client.GetAsync($"/audio/{id}/peaks")).StatusCode);
    }

    [Fact]
    public async Task Status_FailedWithAbsolutePathInError_DoesNotExposeDirectory()
    {
        var client = _factory.CreateClient();
        var id = Guid.NewGuid().ToString("N");
        var source = Path.Combine(_factory.DataDirectory, "missing.wav");
        var jobs = _factory.Services.GetRequiredService<JobStore>();
        await jobs.CreateAsync(id, source);
        await jobs.MarkFailedAsync(id, $"Could not find file '{source}'.");

        var body = await client.GetStringAsync($"/audio/{id}/status");

        Assert.Contains("<source>", body);
        Assert.DoesNotContain(Path.GetFileName(_factory.DataDirectory), body);
    }

    [Fact]
    public async Task Startup_RunningJobAtMaxAttempts_IsFailedNotReprocessed()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wps-attempts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var connectionString = "Data Source=" + Path.Combine(dir, "jobs.db");
            using var factory = new WaveformApiFactory { ConnectionString = connectionString };
            Directory.CreateDirectory(factory.DataDirectory);

            // A valid WAV under the allowed root: if the job were reprocessed it would complete.
            var source = Path.Combine(factory.DataDirectory, "attempts.wav");
            await File.WriteAllBytesAsync(source, SampleWav());
            var id = Guid.NewGuid().ToString("N");

            // Simulate three starts that never finished (e.g. the process died during generation).
            using (var seed = new JobStore(connectionString))
            {
                await seed.CreateAsync(id, source);
                for (var i = 0; i < 3; i++)
                {
                    await seed.MarkRunningAsync(id);
                }
            }

            var client = factory.CreateClient();
            var job = await WaitAsync(client, id);
            Assert.Equal("failed", job.Status);
            Assert.Equal(HttpStatusCode.Conflict, (await client.GetAsync($"/audio/{id}/peaks")).StatusCode);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task UnknownId_Returns404()
    {
        var client = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/audio/nope/status")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/audio/nope/peaks.dat")).StatusCode);
    }

    [Theory]
    [InlineData("start=2&end=1")]
    [InlineData("zoom=0")]
    [InlineData("bits=12")]
    public async Task Peaks_InvalidQuery_Returns400(string query)
    {
        var client = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/audio/any/peaks?{query}")).StatusCode);
    }
}

public sealed class ApiKeyTests : IDisposable
{
    private readonly WaveformApiFactory _factory = new() { ApiKey = "secret" };

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task MissingKey_Returns401_ValidKeyPasses()
    {
        var client = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/audio/x/status")).StatusCode);

        client.DefaultRequestHeaders.Add("X-Api-Key", "secret");
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/audio/x/status")).StatusCode);
    }

    [Fact]
    public async Task Health_DoesNotRequireKey()
    {
        var client = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
    }
}
