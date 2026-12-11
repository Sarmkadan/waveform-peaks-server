using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Options;
using WaveformPeaks.Server;

namespace WaveformPeaks.Tests;

public sealed class OptionsValidationTests
{
    private static readonly string AbsoluteRoot = Path.Combine(Path.GetTempPath(), "wps-validation");

    private static WaveformServerOptions Valid() => new()
    {
        DataDirectory = AbsoluteRoot,
        AllowedPathRoots = [AbsoluteRoot],
    };

    private static WaveformServerOptions Invalid(string scenario)
    {
        var options = Valid();
        switch (scenario)
        {
            case "Bits12": options.Generation.Bits = 12; break;
            case "Levels0": options.Generation.Levels = 0; break;
            case "Levels25": options.Generation.Levels = 25; break;
            case "BaseSamplesPerPixel0": options.Generation.BaseSamplesPerPixel = 0; break;
            case "CoarsestLevelOverflow":
                options.Generation.BaseSamplesPerPixel = 1 << 30;
                options.Generation.Levels = 8;
                break;
            case "StoreTypo": options.Store = "Memmory"; break;
            case "MaxConcurrency0": options.MaxConcurrency = 0; break;
            case "MaxUploadBytes0": options.MaxUploadBytes = 0; break;
            case "BlankDataDirectory": options.DataDirectory = " "; break;
            case "BlankPathRoot": options.AllowedPathRoots = [""]; break;
            case "RelativePathRoot": options.AllowedPathRoots = ["relative/dir"]; break;
            default: throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null);
        }

        return options;
    }

    [Fact]
    public void DefaultOptions_Succeed()
    {
        var result = new WaveformServerOptionsValidator().Validate(null, Valid());

        Assert.True(result.Succeeded);
    }

    [Theory]
    [InlineData("Bits12", "Waveform:Generation:Bits")]
    [InlineData("Levels0", "Waveform:Generation:Levels")]
    [InlineData("Levels25", "Waveform:Generation:Levels")]
    [InlineData("BaseSamplesPerPixel0", "Waveform:Generation:BaseSamplesPerPixel")]
    [InlineData("CoarsestLevelOverflow", "Waveform:Generation:BaseSamplesPerPixel")]
    [InlineData("StoreTypo", "Waveform:Store")]
    [InlineData("MaxConcurrency0", "Waveform:MaxConcurrency")]
    [InlineData("MaxUploadBytes0", "Waveform:MaxUploadBytes")]
    [InlineData("BlankDataDirectory", "Waveform:DataDirectory")]
    [InlineData("BlankPathRoot", "Waveform:AllowedPathRoots:0")]
    [InlineData("RelativePathRoot", "Waveform:AllowedPathRoots:0")]
    public void InvalidValue_Fails_WithKeyNameInMessage(string scenario, string key)
    {
        var result = new WaveformServerOptionsValidator().Validate(null, Invalid(scenario));

        Assert.True(result.Failed);
        Assert.Contains(result.Failures!, f => f.Contains(key, StringComparison.Ordinal));
    }

    [Fact]
    public void MultipleErrors_AreAllReported()
    {
        var options = Valid();
        options.Generation.Bits = 12;
        options.Generation.Levels = 0;

        var result = new WaveformServerOptionsValidator().Validate(null, options);

        Assert.True(result.Failed);
        Assert.Equal(2, result.Failures?.Count());
    }

    [Fact]
    public void InvalidConfiguration_FailsHostStartup()
    {
        using var factory = new WaveformApiFactory();
        using var failing = factory.WithWebHostBuilder(b => b.UseSetting("Waveform:Generation:Bits", "12"));

        Assert.Throws<OptionsValidationException>(() => failing.CreateClient());
    }
}
