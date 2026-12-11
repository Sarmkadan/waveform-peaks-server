using System.Net;
using System.Text.RegularExpressions;

namespace WaveformPeaks.Tests;

public sealed class SamplePageTests : IClassFixture<WaveformApiFactory>
{
    private readonly WaveformApiFactory _factory;

    public SamplePageTests(WaveformApiFactory factory) => _factory = factory;

    private static async Task<string> GetSampleAsync(HttpClient client, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var res = await client.GetAsync("/");
        Assert.Equal(expected, res.StatusCode);
        Assert.Equal("text/html", res.Content.Headers.ContentType?.MediaType);
        return await res.Content.ReadAsStringAsync();
    }

    [Fact]
    public async Task SamplePage_LoadsDependenciesBeforePeaksJs()
    {
        var html = await GetSampleAsync(_factory.CreateClient());

        var konva = html.IndexOf("src=\"https://unpkg.com/konva@", StringComparison.Ordinal);
        var waveformData = html.IndexOf("src=\"https://unpkg.com/waveform-data@", StringComparison.Ordinal);
        var peaksJs = html.IndexOf("src=\"https://unpkg.com/peaks.js@", StringComparison.Ordinal);

        Assert.True(konva >= 0, "konva script tag is missing");
        Assert.True(waveformData >= 0, "waveform-data script tag is missing");
        Assert.True(peaksJs >= 0, "peaks.js script tag is missing");
        Assert.True(konva < peaksJs, "konva must load before peaks.js");
        Assert.True(waveformData < peaksJs, "waveform-data must load before peaks.js");
    }

    [Fact]
    public async Task SamplePage_PinsExactVersions()
    {
        var html = await GetSampleAsync(_factory.CreateClient());

        var scriptUrls = Regex.Matches(html, "<script[^>]*\\bsrc=\"([^\"]+)\"")
            .Select(m => m.Groups[1].Value)
            .ToList();

        Assert.NotEmpty(scriptUrls);
        foreach (var url in scriptUrls)
        {
            Assert.DoesNotMatch(new Regex(@"@\d+/"), url);
        }
    }

    [Fact]
    public async Task SamplePage_ChecksResponseStatus()
    {
        var html = await GetSampleAsync(_factory.CreateClient());

        Assert.Contains(".ok", html, StringComparison.Ordinal);
        Assert.Contains("X-Api-Key", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SamplePage_IsServedWithoutApiKey()
    {
        using var factory = new WaveformApiFactory { ApiKey = "secret" };
        using var client = factory.CreateClient();

        await GetSampleAsync(client);
    }
}
