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

    [Theory]
    [InlineData(double.NaN, 1.0)]
    [InlineData(0.0, double.NaN)]
    public void PixelRange_NaN_Throws(double start, double end)
    {
        var level = Make().Pyramid.Base;
        Assert.Throws<ArgumentOutOfRangeException>(() => TileIndex.PixelRange(level, start, end));
    }

    [Theory]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void PixelRange_InfiniteStart_Throws(double start)
    {
        var level = Make().Pyramid.Base;
        Assert.Throws<ArgumentOutOfRangeException>(() => TileIndex.PixelRange(level, start, null));
    }

    [Fact]
    public void PixelRange_PositiveInfiniteEnd_MeansEndOfAudio()
    {
        var level = Make().Pyramid.Base;
        Assert.Equal((200, 800), TileIndex.PixelRange(level, 2.0, double.PositiveInfinity));
    }

    [Theory]
    [InlineData(50, 60, 1000, 0)]
    [InlineData(-5, 1, 0, 100)]
    public void PixelRange_FiniteValuesBeyondEnd_AreStillClamped(double start, double end, int expectedStart, int expectedCount)
    {
        var level = Make().Pyramid.Base;
        Assert.Equal((expectedStart, expectedCount), TileIndex.PixelRange(level, start, end));
    }

    [Fact]
    public void PixelRange_HugeFiniteValues_DoNotOverflow()
    {
        var level = Make().Pyramid.Base;
        Assert.Equal((0, 1000), TileIndex.PixelRange(level, 0, 1e300));
    }

    [Fact]
    public void DurationSeconds_ComesFromBaseLevel()
    {
        Assert.Equal(10.0, Make().DurationSeconds, 3);
    }
}
