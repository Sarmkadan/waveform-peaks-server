namespace WaveformPeaks.Tests;

public class PixelRangeTests
{
    // 8000 Hz / 80 samples per pixel = 100 px/s.
    private static PeakData Level(int pixels) => new(8000, 80, 1, 16, new short[pixels * 2]);

    [Theory]
    [InlineData(0.0, null, 0, 1000)]
    [InlineData(null, null, 0, 1000)]
    [InlineData(1.234, 1.236, 123, 1)]
    [InlineData(5.0, 5.0, 500, 0)]
    [InlineData(2.0, 1.0, 200, 0)]
    [InlineData(-3.0, 2.0, 0, 200)]
    [InlineData(-3.0, -1.0, 0, 0)]
    [InlineData(9.99, 100.0, 999, 1)]
    [InlineData(10.0, 10.0, 1000, 0)]
    [InlineData(10.5, 11.0, 1000, 0)]
    [InlineData(9.0, null, 900, 100)]
    [InlineData(null, 0.5, 0, 50)]
    public void PixelRange_TableOfInputs(double? start, double? end, int expectedStart, int expectedCount)
    {
        var level = Level(1000);

        Assert.Equal((expectedStart, expectedCount), TileIndex.PixelRange(level, start, end));

        var tile = new TileIndex(new PeakPyramid(new[] { level })).GetTile(start, end, null);
        Assert.Equal(expectedStart, tile.StartPixel);
        Assert.Equal(expectedCount, tile.Peaks.Length);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(0.0, 1.0)]
    [InlineData(3.0, 7.0)]
    [InlineData(-1.0, double.PositiveInfinity)]
    public void PixelRange_EmptyLevel_IsAlwaysZero(double? start, double? end)
    {
        var level = Level(0);

        Assert.Equal((0, 0), TileIndex.PixelRange(level, start, end));
    }

    [Theory]
    [InlineData(null, null, 0, 1)]
    [InlineData(0.5, 0.6, 1, 0)]
    [InlineData(0.0, 1.0, 0, 1)]
    [InlineData(-2.0, 0.005, 0, 1)]
    public void PixelRange_SinglePixelLevel(double? start, double? end, int expectedStart, int expectedCount)
    {
        var level = Level(1);

        Assert.Equal((expectedStart, expectedCount), TileIndex.PixelRange(level, start, end));
    }

    [Fact]
    public void PixelRange_NonIntegralPixelsPerSecond_AdjacentRangesTileWithoutLargeGaps()
    {
        // 44100 / 1024 is not integral, so pixel boundaries fall between seconds.
        var level = new PeakData(44100, 1024, 1, 16, new short[1000 * 2]);
        var pyramid = new PeakPyramid(new[] { level });
        var index = new TileIndex(pyramid);

        var previousStart = 0;
        var previousEnd = 0;
        var first = true;
        for (var t = 0.0; t <= 30.0; t += 0.5)
        {
            var (start, count) = TileIndex.PixelRange(level, t, t + 0.5);
            var end = start + count;

            Assert.True(start >= 0 && end <= level.Length);
            Assert.True(count >= 0);

            if (!first)
            {
                Assert.True(start >= previousStart, $"start went backwards at t={t}");
                Assert.True(previousEnd + 1 >= start, $"gap larger than one pixel before t={t}");
                // floor/ceil widening lets neighbours share at most one boundary pixel.
                Assert.True(start >= previousEnd - 1, $"overlap larger than one pixel before t={t}");
            }

            var tile = index.GetTile(t, t + 0.5, null);
            Assert.Equal(start, tile.StartPixel);
            Assert.Equal(count, tile.Peaks.Length);

            first = false;
            previousStart = start;
            previousEnd = end;
        }

        Assert.Equal(level.Length, previousEnd);
    }
}
