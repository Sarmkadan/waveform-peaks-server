namespace WaveformPeaks.Tests;

public class TileIndexTests
{
    private static TileIndex Make()
    {
        var b = new PeakBuilder(1000, 1, 10);
        b.AddSamples(TestAudio.Sine(10000, 1, 5, 1000));
        return new TileIndex(b.BuildPyramid(5));
    }

    [Theory]
    [InlineData(null, 10)]
    [InlineData(1, 10)]
    [InlineData(10, 10)]
    [InlineData(39, 20)]
    [InlineData(40, 40)]
    [InlineData(100000, 160)]
    public void SelectLevel_PicksCoarsestNotExceedingZoom(int? zoom, int expectedSpp)
    {
        Assert.Equal(expectedSpp, Make().SelectLevel(zoom).SamplesPerPixel);
    }

    [Fact]
    public void GetTile_TimeRange_MapsToPixels()
    {
        var tile = Make().GetTile(1.0, 2.5, 20);
        Assert.Equal(50, tile.StartPixel);
        Assert.Equal(75, tile.Peaks.Length);
        Assert.Equal(20, tile.Peaks.SamplesPerPixel);
    }

    [Fact]
    public void GetTile_BeyondEnd_IsClampedToEmpty()
    {
        var tile = Make().GetTile(50, 60, null);
        Assert.Equal(1000, tile.StartPixel);
        Assert.Equal(0, tile.Peaks.Length);
    }

    [Fact]
    public void DurationSeconds_ComesFromBaseLevel()
    {
        Assert.Equal(10.0, Make().DurationSeconds, 3);
    }
}
