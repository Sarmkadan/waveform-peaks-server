using System.Net;

namespace WaveformPeaks.Tests;

public sealed class ApiTimeRangeTests : IClassFixture<WaveformApiFactory>
{
    private readonly WaveformApiFactory _factory;

    public ApiTimeRangeTests(WaveformApiFactory factory) => _factory = factory;

    [Theory]
    [InlineData("start=NaN&end=NaN")]
    [InlineData("start=NaN")]
    [InlineData("start=Infinity")]
    [InlineData("end=-Infinity")]
    public async Task Peaks_NonFiniteRange_Returns400(string query)
    {
        var client = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/audio/any/peaks?{query}")).StatusCode);
    }
}
