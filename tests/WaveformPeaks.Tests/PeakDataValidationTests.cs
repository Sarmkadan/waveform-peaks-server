namespace WaveformPeaks.Tests;

public class PeakDataValidationTests
{
    [Theory]
    [InlineData(0, 1, 1, 8)]
    [InlineData(8000, 0, 1, 8)]
    [InlineData(8000, 1, 0, 8)]
    [InlineData(8000, 1, 1, 12)]
    public void Ctor_InvalidScalarArgument_ThrowsArgumentOutOfRange(int sampleRate, int samplesPerPixel, int channels, int bits)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new PeakData(sampleRate, samplesPerPixel, channels, bits, [0, 0]));
    }

    [Fact]
    public void Ctor_UnsupportedBits_MessageMentionsAllowedDepths()
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => new PeakData(8000, 1, 1, 12, [0, 0]));

        Assert.Contains("8 or 16", ex.Message);
    }

    [Fact]
    public void Ctor_DataLengthNotMultipleOfPairsPerFrame_Throws()
    {
        Assert.Throws<ArgumentException>(() => new PeakData(8000, 1, 1, 8, [1, 2, 3]));
        Assert.Throws<ArgumentException>(() => new PeakData(8000, 1, 2, 8, [1, 2, 3, 4, 5, 6]));
    }

    [Fact]
    public void Ctor_DataLengthMatchesChannels_Accepted()
    {
        var mono = new PeakData(8000, 1, 1, 8, [1, 2, 3, 4]);
        var stereo = new PeakData(8000, 1, 2, 8, [1, 2, 3, 4]);

        Assert.Equal(2, mono.Length);
        Assert.Equal(1, stereo.Length);
    }

    [Fact]
    public void Ctor_NullData_ThrowsArgumentNull()
    {
        Assert.Throws<ArgumentNullException>(() => new PeakData(8000, 1, 1, 8, null!));
    }

    [Fact]
    public void Accessors_StereoTwoPixels_ReturnChannelAndPixelValues()
    {
        var level = new PeakData(8000, 1, 2, 16, [-1, 2, -3, 4, -1, 2, -3, 4]);

        Assert.Equal(2, level.Length);
        Assert.Equal(-1, level.Min(0, 0));
        Assert.Equal(2, level.Max(0, 0));
        Assert.Equal(-3, level.Min(0, 1));
        Assert.Equal(4, level.Max(0, 1));
        Assert.Equal(-1, level.Min(1, 0));
        Assert.Equal(2, level.Max(1, 0));
        Assert.Equal(-3, level.Min(1, 1));
        Assert.Equal(4, level.Max(1, 1));
    }

    [Fact]
    public void Accessors_ChannelDefaultsToZero()
    {
        var level = new PeakData(8000, 1, 2, 16, [-1, 2, -3, 4]);

        Assert.Equal(level.Min(0, 0), level.Min(0));
        Assert.Equal(level.Max(0, 0), level.Max(0));
    }

    [Fact]
    public void ToBits_SameBits_ReturnsSameInstance()
    {
        var level = new PeakData(8000, 1, 1, 8, [1, 2]);

        Assert.Same(level, level.ToBits(8));
    }

    [Fact]
    public void ToBits_16To8_ScalesExtremes()
    {
        var level = new PeakData(8000, 1, 1, 16, [-32768, 32767]);

        var converted = level.ToBits(8);

        Assert.Equal(8, converted.Bits);
        Assert.Equal(new short[] { -128, 127 }, converted.Data);
    }

    [Fact]
    public void ToBits_8To16_ShiftsLeft()
    {
        var level = new PeakData(8000, 1, 1, 8, [-128, 127]);

        var converted = level.ToBits(16);

        Assert.Equal(16, converted.Bits);
        Assert.Equal(-32768, converted.Data[0]);
    }

    [Fact]
    public void ToBits_UnsupportedBits_Throws()
    {
        var level = new PeakData(8000, 1, 1, 8, [1, 2]);

        Assert.Throws<ArgumentOutOfRangeException>(() => level.ToBits(12));
    }

    [Fact]
    public void Slice_MiddlePixel_CopiesCorrectPair()
    {
        var level = new PeakData(8000, 1, 1, 16, [1, 2, 3, 4, 5, 6]);

        var slice = level.Slice(1, 1);

        Assert.Equal(new short[] { 3, 4 }, slice.Data);
        Assert.Equal(1, slice.Length);
    }

    [Fact]
    public void Slice_ReturnsNewArray_MutatingSliceDoesNotChangeSource()
    {
        var level = new PeakData(8000, 1, 1, 16, [1, 2, 3, 4]);

        var slice = level.Slice(1, 1);
        slice.Data[0] = 99;

        Assert.NotSame(level.Data, slice.Data);
        Assert.Equal(new short[] { 1, 2, 3, 4 }, level.Data);
    }

    [Fact]
    public void Slice_ZeroCount_ReturnsEmptyLevel()
    {
        var level = new PeakData(8000, 1, 1, 16, [1, 2, 3, 4]);

        var slice = level.Slice(0, 0);

        Assert.Equal(0, slice.Length);
        Assert.Empty(slice.Data);
    }

    [Fact]
    public void Slice_ExceedsLength_Throws()
    {
        var level = new PeakData(8000, 1, 1, 16, [1, 2, 3, 4]);

        Assert.Throws<ArgumentOutOfRangeException>(() => level.Slice(2, 1));
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(0, -1)]
    public void Slice_NegativeArguments_Throw(int start, int count)
    {
        var level = new PeakData(8000, 1, 1, 16, [1, 2, 3, 4]);

        Assert.Throws<ArgumentOutOfRangeException>(() => level.Slice(start, count));
    }

    [Fact]
    public void Pyramid_LevelsGivenOutOfOrder_AreSortedFinestFirst()
    {
        var coarse = new PeakData(8000, 4, 1, 8, [1, 2]);
        var fine = new PeakData(8000, 1, 1, 8, [1, 2, 3, 4]);
        var middle = new PeakData(8000, 2, 1, 8, [1, 2]);

        var pyramid = new PeakPyramid([coarse, fine, middle]);

        Assert.Equal(new[] { 1, 2, 4 }, pyramid.Levels.Select(l => l.SamplesPerPixel));
        Assert.Same(fine, pyramid.Base);
    }

    [Fact]
    public void Pyramid_EmptyLevels_Throws()
    {
        Assert.Throws<ArgumentException>(() => new PeakPyramid(Array.Empty<PeakData>()));
    }

    [Fact]
    public void Pyramid_DuplicateSamplesPerPixel_Throws()
    {
        var a = new PeakData(8000, 2, 1, 8, [1, 2]);
        var b = new PeakData(8000, 2, 1, 8, [3, 4]);

        Assert.Throws<ArgumentException>(() => new PeakPyramid([a, b]));
    }

    [Fact]
    public void Pyramid_MismatchedSampleRate_Throws()
    {
        var a = new PeakData(8000, 1, 1, 8, [1, 2]);
        var b = new PeakData(44100, 2, 1, 8, [3, 4]);

        Assert.Throws<ArgumentException>(() => new PeakPyramid([a, b]));
    }

    [Fact]
    public void Pyramid_MismatchedChannels_Throws()
    {
        var a = new PeakData(8000, 1, 1, 8, [1, 2]);
        var b = new PeakData(8000, 2, 2, 8, [3, 4, 5, 6]);

        Assert.Throws<ArgumentException>(() => new PeakPyramid([a, b]));
    }

    [Fact]
    public void FromBase_LevelCountOne_ReturnsOnlyBase()
    {
        var level = new PeakData(8000, 1, 1, 8, [1, 2, 3, 4, 5, 6]);

        var pyramid = PeakPyramid.FromBase(level, 1);

        Assert.Single(pyramid.Levels);
        Assert.Same(level, pyramid.Base);
    }

    [Fact]
    public void FromBase_LevelCountExceedsLength_StopsAtOnePixel()
    {
        var level = new PeakData(8000, 1, 1, 8, [1, 2, 3, 4, 5, 6]);

        var pyramid = PeakPyramid.FromBase(level, 5);

        Assert.Equal(new[] { 3, 2, 1 }, pyramid.Levels.Select(l => l.Length));
        Assert.Equal(new[] { 1, 2, 4 }, pyramid.Levels.Select(l => l.SamplesPerPixel));
    }

    [Fact]
    public void FromBase_ZeroLevelCount_Throws()
    {
        var level = new PeakData(8000, 1, 1, 8, [1, 2]);

        Assert.Throws<ArgumentOutOfRangeException>(() => PeakPyramid.FromBase(level, 0));
    }

    [Fact]
    public void Pyramid_PropertiesReflectFinestLevel()
    {
        var fine = new PeakData(22050, 1, 2, 8, [1, 2, 3, 4, 5, 6, 7, 8]);
        var coarse = new PeakData(22050, 2, 2, 8, [1, 2, 3, 4]);

        var pyramid = new PeakPyramid([coarse, fine]);

        Assert.Same(fine, pyramid.Base);
        Assert.Equal(22050, pyramid.SampleRate);
        Assert.Equal(2, pyramid.Channels);
    }
}
