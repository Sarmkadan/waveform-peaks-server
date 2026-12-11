using System.Globalization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using WaveformPeaks.Server;

namespace WaveformPeaks.Tests;

public sealed class UploadLimitConfigTests
{
    private const long MultipartOverheadBytes = 1024 * 1024;

    [Fact]
    public void DefaultLimitsAllowTwoGiBUploadPlusOverhead()
    {
        using var factory = new WaveformApiFactory();

        AssertLimits(factory, 2L * 1024 * 1024 * 1024 + MultipartOverheadBytes);
    }

    [Fact]
    public void LimitsFollowConfiguredMaxUploadBytes()
    {
        using var baseFactory = new WaveformApiFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder =>
            builder.UseSetting("Waveform:MaxUploadBytes", 200000000L.ToString(CultureInfo.InvariantCulture)));

        AssertLimits(factory, 200000000L + MultipartOverheadBytes);
    }

    private static void AssertLimits(WebApplicationFactory<Program> factory, long expected)
    {
        var formLimit = factory.Services.GetRequiredService<IOptions<FormOptions>>().Value.MultipartBodyLengthLimit;
        var kestrelLimit = factory.Services.GetRequiredService<IOptions<KestrelServerOptions>>().Value.Limits.MaxRequestBodySize;

        Assert.Equal(expected, formLimit);
        Assert.Equal(expected, kestrelLimit);
    }
}
