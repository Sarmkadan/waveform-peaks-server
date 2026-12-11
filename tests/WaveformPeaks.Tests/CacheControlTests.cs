using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using WaveformPeaks.Server;

namespace WaveformPeaks.Tests;

public sealed class CacheControlTests
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    private static byte[] SampleWav() => TestAudio.Wav16(TestAudio.Sine(8000 * 2, 2, 220, 8000), 2, 8000);

    private static async Task<string> CompletedUploadAsync(HttpClient client)
    {
        using var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(SampleWav());
        content.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(content, "file", "tone.wav");
        var res = await client.PostAsync("/audio", form);
        Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
        var id = (await res.Content.ReadFromJsonAsync<JobResponse>(_json))!.Id;

        for (var i = 0; i < 200; i++)
        {
            var job = await client.GetFromJsonAsync<JobResponse>($"/audio/{id}/status", _json);
            if (job!.Status == "completed")
            {
                return id;
            }

            if (job.Status == "failed")
            {
                break;
            }

            await Task.Delay(25);
        }

        throw new TimeoutException("Job did not complete.");
    }

    [Fact]
    public async Task NoApiKey_PeaksDat_IsPublic()
    {
        using var factory = new WaveformApiFactory();
        var client = factory.CreateClient();
        var id = await CompletedUploadAsync(client);

        var res = await client.GetAsync($"/audio/{id}/peaks.dat");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var cc = res.Headers.CacheControl!;
        Assert.True(cc.Public);
        Assert.False(cc.Private);
        Assert.Equal(TimeSpan.FromSeconds(3600), cc.MaxAge);
    }

    [Fact]
    public async Task ApiKeySet_PeaksDat_IsPrivate()
    {
        using var factory = new WaveformApiFactory { ApiKey = "k" };
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "k");
        var id = await CompletedUploadAsync(client);

        var res = await client.GetAsync($"/audio/{id}/peaks.dat");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var cc = res.Headers.CacheControl!;
        Assert.True(cc.Private);
        Assert.False(cc.Public);
        Assert.Equal(TimeSpan.FromSeconds(3600), cc.MaxAge);
    }

    [Fact]
    public async Task CacheMaxAgeZero_SendsNoCache()
    {
        using var factory = new WaveformApiFactory { CacheMaxAgeSeconds = 0 };
        var client = factory.CreateClient();
        var id = await CompletedUploadAsync(client);

        var res = await client.GetAsync($"/audio/{id}/peaks.dat");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.True(res.Headers.CacheControl!.NoCache);
        Assert.Null(res.Headers.CacheControl.MaxAge);
    }
}
