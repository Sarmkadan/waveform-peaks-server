namespace WaveformPeaks.Tests;

public class PyramidPropertyTests
{
    private const int SampleRate = 44100;

    public static IEnumerable<object[]> Seeds() => Enumerable.Range(1, 40).Select(seed => new object[] { seed });

    public static IEnumerable<object[]> InvalidPeakDataCases()
    {
        // sampleRate, samplesPerPixel, channels, bits, dataLength, isRangeError
        yield return [SampleRate, 1, 1, 12, 2, true];
        yield return [SampleRate, 1, 1, 16, 3, false];
        yield return [SampleRate, 1, 3, 16, 4, false];
        yield return [0, 1, 1, 16, 2, true];
        yield return [SampleRate, 0, 1, 16, 2, true];
        yield return [SampleRate, 1, 0, 16, 2, true];
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Builder_MatchesNaiveReference(int seed)
    {
        var rng = new Random(seed);
        var channels = rng.Next(1, 7);
        var samplesPerPixel = rng.Next(1, 51);
        var frames = rng.Next(0, 2001);
        var samples = RandomSamples(rng, frames * channels);

        var builder = new PeakBuilder(SampleRate, channels, samplesPerPixel);
        FeedInRandomChunks(builder, samples, rng);
        var peaks = builder.Build();

        Assert.Equal(NaivePeaks(samples, channels, samplesPerPixel), peaks.Data);
        Assert.Equal(frames, builder.FramesProcessed);
        Assert.Equal((frames + samplesPerPixel - 1) / samplesPerPixel, peaks.Length);
    }

    [Fact]
    public void Builder_TrailingIncompleteFrame_IsNotCountedAsFrame()
    {
        var builder = new PeakBuilder(SampleRate, 2, 4);
        builder.AddSamples([1, 2, 3, 4, 5]);
        builder.Build();

        Assert.Equal(2, builder.FramesProcessed);
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Pyramid_EachLevelCoversItsBasePixels(int seed)
    {
        var pyramid = RandomPyramid(new Random(seed));
        var baseLevel = pyramid.Base;

        for (var level = 0; level < pyramid.Levels.Count; level++)
        {
            var current = pyramid.Levels[level];
            var span = 1 << level;
            for (var p = 0; p < current.Length; p++)
            {
                var start = p * span;
                var end = Math.Min((p + 1) * span, baseLevel.Length);
                for (var c = 0; c < baseLevel.Channels; c++)
                {
                    var expectedMin = short.MaxValue;
                    var expectedMax = short.MinValue;
                    for (var b = start; b < end; b++)
                    {
                        expectedMin = Math.Min(expectedMin, baseLevel.Min(b, c));
                        expectedMax = Math.Max(expectedMax, baseLevel.Max(b, c));
                    }

                    Assert.Equal(expectedMin, current.Min(p, c));
                    Assert.Equal(expectedMax, current.Max(p, c));
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Pyramid_LevelLengthsHalveRoundingUp(int seed)
    {
        var pyramid = RandomPyramid(new Random(seed));

        for (var i = 0; i + 1 < pyramid.Levels.Count; i++)
        {
            Assert.Equal((pyramid.Levels[i].Length + 1) / 2, pyramid.Levels[i + 1].Length);
            Assert.Equal(pyramid.Levels[i].SamplesPerPixel * 2, pyramid.Levels[i + 1].SamplesPerPixel);
        }
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Pyramid_MinNeverExceedsMax(int seed)
    {
        var rng = new Random(seed);
        var channels = rng.Next(1, 7);
        var samplesPerPixel = rng.Next(1, 51);
        var frames = rng.Next(1, 2001);
        var builder = new PeakBuilder(SampleRate, channels, samplesPerPixel);
        FeedInRandomChunks(builder, RandomSamples(rng, frames * channels), rng);
        var pyramid = builder.BuildPyramid(rng.Next(1, 13));

        foreach (var level in pyramid.Levels)
        {
            for (var p = 0; p < level.Length; p++)
            {
                for (var c = 0; c < level.Channels; c++)
                {
                    Assert.True(level.Min(p, c) <= level.Max(p, c));
                }
            }
        }
    }

    [Fact]
    public void Pyramid_StopsAtSinglePixel()
    {
        var baseLevel = new PeakData(SampleRate, 1, 1, 16, new short[10]);
        var pyramid = PeakPyramid.FromBase(baseLevel, 10);

        Assert.Equal([5, 3, 2, 1], pyramid.Levels.Select(l => l.Length));
    }

    [Fact]
    public void Pyramid_LevelCountOne_ReturnsBaseOnly()
    {
        var baseLevel = new PeakData(SampleRate, 1, 1, 16, new short[10]);
        var pyramid = PeakPyramid.FromBase(baseLevel, 1);

        Assert.Single(pyramid.Levels);
        Assert.Same(baseLevel, pyramid.Base);
    }

    [Fact]
    public void Pyramid_FromBase_ZeroLevels_Throws()
    {
        var baseLevel = new PeakData(SampleRate, 1, 1, 16, new short[10]);

        Assert.Throws<ArgumentOutOfRangeException>(() => PeakPyramid.FromBase(baseLevel, 0));
    }

    [Fact]
    public void PyramidCtor_SortsLevelsBySamplesPerPixel()
    {
        var pyramid = new PeakPyramid(
        [
            new PeakData(SampleRate, 40, 1, 16, new short[2]),
            new PeakData(SampleRate, 10, 1, 16, new short[2]),
            new PeakData(SampleRate, 20, 1, 16, new short[2]),
        ]);

        Assert.Equal([10, 20, 40], pyramid.Levels.Select(l => l.SamplesPerPixel));
        Assert.Equal(10, pyramid.Base.SamplesPerPixel);
    }

    [Fact]
    public void PyramidCtor_MixedSampleRate_Throws()
    {
        var levels = new[]
        {
            new PeakData(SampleRate, 1, 1, 16, new short[2]),
            new PeakData(SampleRate / 2, 2, 1, 16, new short[2]),
        };

        Assert.Throws<ArgumentException>(() => new PeakPyramid(levels));
    }

    [Fact]
    public void PyramidCtor_MixedChannels_Throws()
    {
        var levels = new[]
        {
            new PeakData(SampleRate, 1, 1, 16, new short[2]),
            new PeakData(SampleRate, 2, 2, 16, new short[4]),
        };

        Assert.Throws<ArgumentException>(() => new PeakPyramid(levels));
    }

    [Fact]
    public void PyramidCtor_DuplicateSpp_Throws()
    {
        var levels = new[]
        {
            new PeakData(SampleRate, 4, 1, 16, new short[2]),
            new PeakData(SampleRate, 4, 1, 16, new short[4]),
        };

        Assert.Throws<ArgumentException>(() => new PeakPyramid(levels));
    }

    [Fact]
    public void PyramidCtor_Empty_Throws()
    {
        Assert.Throws<ArgumentException>(() => new PeakPyramid(Array.Empty<PeakData>()));
    }

    [Theory]
    [MemberData(nameof(InvalidPeakDataCases))]
    public void PeakDataCtor_InvalidArguments_Throw(
        int sampleRate, int samplesPerPixel, int channels, int bits, int dataLength, bool isRangeError)
    {
        var data = new short[dataLength];
        var ex = Record.Exception(() => new PeakData(sampleRate, samplesPerPixel, channels, bits, data));

        Assert.NotNull(ex);
        Assert.IsAssignableFrom<ArgumentException>(ex);
        if (isRangeError)
        {
            Assert.IsType<ArgumentOutOfRangeException>(ex);
        }
        else
        {
            Assert.IsType<ArgumentException>(ex);
        }
    }

    [Fact]
    public void Slice_ReturnsCopyOfRequestedPixels()
    {
        var rng = new Random(7);
        var original = new PeakData(SampleRate, 4, 3, 16, RandomSamples(rng, 10 * 3 * 2));
        var snapshot = original.Data.ToArray();

        var slice = original.Slice(2, 3);

        Assert.Equal(3, slice.Length);
        for (var c = 0; c < 3; c++)
        {
            Assert.Equal(original.Min(2, c), slice.Min(0, c));
            Assert.Equal(original.Max(2, c), slice.Max(0, c));
        }

        slice.Data[0] = 0;
        slice.Data[1] = 0;
        Assert.Equal(snapshot, original.Data);
    }

    [Theory]
    [InlineData(8, 3)]
    [InlineData(-1, 1)]
    [InlineData(0, -1)]
    public void Slice_OutOfRange_Throws(int start, int count)
    {
        var level = new PeakData(SampleRate, 1, 1, 16, new short[20]);

        Assert.Throws<ArgumentOutOfRangeException>(() => level.Slice(start, count));
    }

    [Fact]
    public void Slice_EmptyAtEnd_IsAllowed()
    {
        var level = new PeakData(SampleRate, 1, 1, 16, new short[20]);

        Assert.Equal(0, level.Slice(10, 0).Length);
    }

    [Fact]
    public void ToBits_EightToSixteen_ShiftsLeft()
    {
        var level = new PeakData(SampleRate, 1, 1, 8, [-128, 127, 1, -1]);
        var converted = level.ToBits(16);

        Assert.Equal(16, converted.Bits);
        Assert.Equal(new short[] { -32768, 32512, 256, -256 }, converted.Data);
    }

    [Fact]
    public void ToBits_SameDepth_ReturnsSameInstance()
    {
        var level = new PeakData(SampleRate, 1, 1, 16, new short[2]);

        Assert.Same(level, level.ToBits(16));
    }

    [Fact]
    public void ToBits_Invalid_Throws()
    {
        var level = new PeakData(SampleRate, 1, 1, 16, new short[2]);

        Assert.Throws<ArgumentOutOfRangeException>(() => level.ToBits(12));
    }

    private static short[] RandomSamples(Random rng, int count)
    {
        var samples = new short[count];
        for (var i = 0; i < count; i++)
        {
            samples[i] = (short)rng.Next(short.MinValue, short.MaxValue + 1);
        }

        return samples;
    }

    private static void FeedInRandomChunks(PeakBuilder builder, short[] samples, Random rng)
    {
        var position = 0;
        while (position < samples.Length)
        {
            var count = Math.Min(rng.Next(1, 98), samples.Length - position);
            builder.AddSamples(samples.AsSpan(position, count));
            position += count;
        }
    }

    private static PeakPyramid RandomPyramid(Random rng)
    {
        var channels = rng.Next(1, 7);
        var samplesPerPixel = rng.Next(1, 51);
        var frames = rng.Next(1, 2001);
        var builder = new PeakBuilder(SampleRate, channels, samplesPerPixel);
        FeedInRandomChunks(builder, RandomSamples(rng, frames * channels), rng);
        return builder.BuildPyramid(rng.Next(1, 13));
    }

    private static short[] NaivePeaks(short[] interleaved, int channels, int samplesPerPixel)
    {
        var frames = interleaved.Length / channels;
        var pixels = (frames + samplesPerPixel - 1) / samplesPerPixel;
        var result = new short[pixels * channels * 2];
        for (var p = 0; p < pixels; p++)
        {
            var end = Math.Min((p + 1) * samplesPerPixel, frames);
            for (var c = 0; c < channels; c++)
            {
                var min = short.MaxValue;
                var max = short.MinValue;
                for (var f = p * samplesPerPixel; f < end; f++)
                {
                    var sample = interleaved[(f * channels) + c];
                    min = Math.Min(min, sample);
                    max = Math.Max(max, sample);
                }

                var index = ((p * channels) + c) * 2;
                result[index] = min;
                result[index + 1] = max;
            }
        }

        return result;
    }
}
