using System.Net;
using System.Net.Http.Headers;

namespace WaveformPeaks.Tests;

public sealed class ApiKeyMiddlewareTests : IDisposable
{
    private const string Key = "s3cret-Key";

    private readonly WaveformApiFactory _factory = new() { ApiKey = Key };

    public void Dispose() => _factory.Dispose();

    private async Task<HttpResponseMessage> GetAsync(string url, string? headerValue = null)
    {
        var client = _factory.CreateClient();
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (headerValue is not null)
        {
            req.Headers.TryAddWithoutValidation("X-Api-Key", headerValue);
        }

        return await client.SendAsync(req);
    }

    [Fact]
    public async Task WrongKey_Returns401()
    {
        using var res = await GetAsync("/audio/x/status", "wrong");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task KeyWithDifferentLength_Returns401()
    {
        using (var longer = await GetAsync("/audio/x/status", Key + "-and-more"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, longer.StatusCode);
        }

        using var shorter = await GetAsync("/audio/x/status", "s");
        Assert.Equal(HttpStatusCode.Unauthorized, shorter.StatusCode);
    }

    [Fact]
    public async Task KeyDiffersOnlyInCase_Returns401()
    {
        using var res = await GetAsync("/audio/x/status", "S3CRET-KEY");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task QueryParameter_IsAccepted()
    {
        using var res = await GetAsync($"/audio/x/status?api_key={Key}");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    [Fact]
    public async Task WrongQueryParameter_Returns401()
    {
        using var res = await GetAsync("/audio/x/status?api_key=wrong");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task WrongHeader_WithCorrectQuery_Returns401()
    {
        // A present, non-empty header wins over the query parameter, even when the query is correct.
        using var res = await GetAsync($"/audio/x/status?api_key={Key}", "wrong");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task CorrectHeader_WithWrongQuery_IsAccepted()
    {
        using var res = await GetAsync("/audio/x/status?api_key=wrong", Key);
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    [Fact]
    public async Task EmptyHeader_FallsBackToQuery()
    {
        using var res = await GetAsync($"/audio/x/status?api_key={Key}", "");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    [Fact]
    public async Task PathMatchIsCaseInsensitive()
    {
        using var res = await GetAsync("/AUDIO/x/status");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task SiblingPath_IsNotGated()
    {
        using var res = await GetAsync("/audiofoo");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    [Fact]
    public async Task PostUpload_WithoutKey_Returns401_AndStoresNothing()
    {
        var client = _factory.CreateClient();
        using var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(TestAudio.Wav16(TestAudio.Sine(8000 * 2, 2, 220, 8000), 2, 8000));
        content.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(content, "file", "tone.wav");

        using var res = await client.PostAsync("/audio", form);
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);

        var uploads = Path.Combine(_factory.DataDirectory, "uploads");
        Assert.False(Directory.Exists(uploads) && Directory.EnumerateFileSystemEntries(uploads).Any());
    }

    [Fact]
    public async Task StaticSamplePage_IsNotGated()
    {
        using var res = await GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [Fact]
    public async Task Unauthorized_HasEmptyBody()
    {
        using var res = await GetAsync("/audio/x/status", "wrong");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        Assert.Equal(0L, res.Content.Headers.ContentLength);
        Assert.Empty(await res.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task KeyWithLeadingOrTrailingSpace_Returns401()
    {
        using var res = await GetAsync($"/audio/x/status?api_key=%20{Key}");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task NonAsciiSuppliedKey_Returns401_NotServerError()
    {
        using var res = await GetAsync("/audio/x/status?api_key=%D0%BA%D0%BB%D1%8E%D1%87");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task EmptyConfiguredKey_DisablesGate()
    {
        using var open = new WaveformApiFactory { ApiKey = "" };
        using var client = open.CreateClient();
        using var res = await client.GetAsync("/audio/x/status");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }
}
