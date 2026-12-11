using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using WaveformPeaks.Server;

namespace WaveformPeaks.Tests;

/// <summary>
/// Pins the HTTP contract (status codes, headers, content types, error responses) that clients such as peaks.js and
/// curl scripts depend on, so refactors of upload streaming and ETag handling cannot change it unnoticed.
/// </summary>
public sealed class ApiContractTests : IClassFixture<WaveformApiFactory>
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);
    private readonly WaveformApiFactory _factory;

    public ApiContractTests(WaveformApiFactory factory) => _factory = factory;

    private static byte[] SampleWav() => TestAudio.Wav16(TestAudio.Sine(8000 * 2, 2, 220, 8000), 2, 8000);

    private static async Task<string> UploadAsync(HttpClient client, byte[] wav, string fileName = "tone.wav")
    {
        using var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(wav);
        content.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(content, "file", fileName);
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

    private static async Task<string> ReadyJobAsync(HttpClient client)
    {
        var id = await UploadAsync(client, SampleWav());
        await WaitAsync(client, id);
        return id;
    }

    [Fact]
    public async Task Post_TextPlainBody_Returns415()
    {
        var client = _factory.CreateClient();
        var res = await client.PostAsync("/audio", new StringContent("hello", Encoding.UTF8, "text/plain"));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, res.StatusCode);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"path\":\"  \"}")]
    public async Task Post_JsonWithoutPath_Returns400(string body)
    {
        var client = _factory.CreateClient();
        var res = await client.PostAsync("/audio", new StringContent(body, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Post_MalformedJson_Returns400()
    {
        var client = _factory.CreateClient();
        var res = await client.PostAsync("/audio", new StringContent("{", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Post_MultipartWithEmptyFile_Returns400()
    {
        var client = _factory.CreateClient();
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(Array.Empty<byte>()), "file", "empty.wav");
        var res = await client.PostAsync("/audio", form);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Post_MultipartWithoutFile_Returns400()
    {
        var client = _factory.CreateClient();
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("value"), "name");
        var res = await client.PostAsync("/audio", form);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Post_RegisterMissingFileInsideRoot_Returns404()
    {
        var client = _factory.CreateClient();
        var path = Path.Combine(_factory.DataDirectory, "missing.wav");
        var res = await client.PostAsJsonAsync("/audio", new { path });
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    [Fact]
    public async Task Post_Upload_ReturnsLocationOfStatusRoute()
    {
        var client = _factory.CreateClient();
        using var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(SampleWav());
        content.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(content, "file", "tone.wav");

        var res = await client.PostAsync("/audio", form);
        Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
        var job = await res.Content.ReadFromJsonAsync<JobResponse>(_json);
        Assert.NotNull(job);
        Assert.Equal($"/audio/{job.Id}/status", res.Headers.Location?.OriginalString);
        Assert.Equal("queued", job.Status);
    }

    [Fact]
    public async Task Upload_UnknownExtension_IsStillProcessed()
    {
        var client = _factory.CreateClient();
        var id = await UploadAsync(client, SampleWav(), "tone.xyz");
        var job = await WaitAsync(client, id);
        Assert.Equal("completed", job.Status);
    }

    [Fact]
    public async Task Peaks_AcceptOctetStream_ReturnsBinaryWithStartHeader()
    {
        var client = _factory.CreateClient();
        var id = await ReadyJobAsync(client);

        using var req = new HttpRequestMessage(HttpMethod.Get, $"/audio/{id}/peaks?start=0.5&end=1.0&zoom=128");
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
        var res = await client.SendAsync(req);

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("application/octet-stream", res.Content.Headers.ContentType!.MediaType);
        Assert.Equal("31", res.Headers.GetValues("X-Peaks-Start").Single());
        var level = PeakFile.Parse(await res.Content.ReadAsByteArrayAsync());
        Assert.Equal(32, level.Length);
        Assert.Equal(128, level.SamplesPerPixel);
    }

    [Fact]
    public async Task Peaks_FormatJsonOverridesAcceptHeader()
    {
        var client = _factory.CreateClient();
        var id = await ReadyJobAsync(client);

        using var req = new HttpRequestMessage(HttpMethod.Get, $"/audio/{id}/peaks?start=0.5&end=1.0&zoom=128&format=json");
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
        var res = await client.SendAsync(req);

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("application/json", res.Content.Headers.ContentType!.MediaType);
    }

    [Fact]
    public async Task Peaks_SetsCacheAndVaryHeaders()
    {
        var client = _factory.CreateClient();
        var id = await ReadyJobAsync(client);

        var res = await client.GetAsync($"/audio/{id}/peaks?zoom=64");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("public, max-age=3600", res.Headers.CacheControl!.ToString());
        Assert.Contains("Accept", res.Headers.GetValues("Vary"));
        Assert.NotNull(res.Headers.ETag);
    }

    [Fact]
    public async Task PeaksDat_SetsCacheHeaderAndAttachmentName()
    {
        var client = _factory.CreateClient();
        var id = await ReadyJobAsync(client);

        var res = await client.GetAsync($"/audio/{id}/peaks.dat");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("public, max-age=3600", res.Headers.CacheControl!.ToString());
        Assert.Equal($"{id}.dat", res.Content.Headers.ContentDisposition!.FileName);
    }

    [Theory]
    [InlineData("zoom=64", 64, 250)]
    [InlineData("zoom=128", 128, 125)]
    [InlineData("zoom=300", 256, 63)]
    [InlineData("zoom=100000", 512, 32)]
    [InlineData("", 64, 250)]
    public async Task PeaksDat_ZoomSelectsLevel(string query, int expectedSamplesPerPixel, int expectedLength)
    {
        var client = _factory.CreateClient();
        var id = await ReadyJobAsync(client);

        var url = string.IsNullOrEmpty(query) ? $"/audio/{id}/peaks.dat" : $"/audio/{id}/peaks.dat?{query}";
        var level = PeakFile.Parse(await client.GetByteArrayAsync(url));

        Assert.Equal(expectedSamplesPerPixel, level.SamplesPerPixel);
        Assert.Equal(expectedLength, level.Length);
    }

    [Fact]
    public async Task Peaks_JsonEightBit_ValuesFitSignedByte()
    {
        var client = _factory.CreateClient();
        var id = await ReadyJobAsync(client);

        var tile = await client.GetFromJsonAsync<PeaksJson>($"/audio/{id}/peaks?bits=8&zoom=64", _json);

        Assert.NotNull(tile);
        Assert.Equal(8, tile.Bits);
        Assert.All(tile.Data, v => Assert.InRange(v, -128, 127));
    }

    [Fact]
    public async Task Peaks_StartBeyondEnd_ReturnsEmptyTileAtEnd()
    {
        var client = _factory.CreateClient();
        var id = await ReadyJobAsync(client);

        var tile = await client.GetFromJsonAsync<PeaksJson>($"/audio/{id}/peaks?start=50&zoom=64", _json);

        Assert.NotNull(tile);
        Assert.Equal(0, tile.Length);
        Assert.Equal(250, tile.Start);
    }

    [Fact]
    public async Task Peaks_NoRange_ReturnsWholeBaseLevel()
    {
        var client = _factory.CreateClient();
        var id = await ReadyJobAsync(client);

        var tile = await client.GetFromJsonAsync<PeaksJson>($"/audio/{id}/peaks", _json);

        Assert.NotNull(tile);
        Assert.Equal(250, tile.Length);
        Assert.Equal(1000, tile.Data.Length);
    }

    [Fact]
    public async Task Peaks_NonNumericZoom_Returns400()
    {
        var client = _factory.CreateClient();
        var id = await ReadyJobAsync(client);

        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/audio/{id}/peaks?zoom=abc")).StatusCode);
    }

    [Fact]
    public async Task Peaks_UnknownId_Returns404()
    {
        var client = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/audio/does-not-exist/peaks")).StatusCode);
    }

    [Fact]
    public async Task Status_ContainsTimestamps()
    {
        var client = _factory.CreateClient();
        var id = await ReadyJobAsync(client);

        var job = await client.GetFromJsonAsync<JobResponse>($"/audio/{id}/status", _json);

        Assert.NotNull(job);
        var now = DateTimeOffset.UtcNow;
        Assert.True(job.CreatedAt <= job.UpdatedAt);
        Assert.True(Math.Abs((now - job.CreatedAt).TotalMinutes) < 1, "createdAt is not within one minute of now");
        Assert.True(Math.Abs((now - job.UpdatedAt).TotalMinutes) < 1, "updatedAt is not within one minute of now");
    }

    [Fact]
    public async Task Health_ReturnsOkJson()
    {
        var client = _factory.CreateClient();
        var res = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("application/json", res.Content.Headers.ContentType!.MediaType);
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        Assert.Equal("ok", doc.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Root_ServesSamplePage()
    {
        var client = _factory.CreateClient();
        var res = await client.GetAsync("/");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("text/html", res.Content.Headers.ContentType!.MediaType);
        Assert.Contains("peaks.js", await res.Content.ReadAsStringAsync());
    }
}
