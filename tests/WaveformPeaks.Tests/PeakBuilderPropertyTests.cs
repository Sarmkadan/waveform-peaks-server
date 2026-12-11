namespace WaveformPeaks.Tests;

public class PeakBuilderPropertyTests
{
    private const int SampleRate = 44100;

    public static IEnumerable<object[]> Seeds() => Enumerable.Range(1, 200).Select(seed => new object[] { seed });

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Build_AnyChunking_MatchesNaiveReference(int seed)
    {
        var rng = new Random(seed);
        var channels = rng.Next(1, 9);
        var samplesPerPixel = rng.Next(1, 38);
        var frames = rng.Next(0, 501);
        var samples = RandomSamples(rng, frames * channels);

        var builder = new PeakBuilder(SampleRate, channels, samplesPerPixel);
        FeedInRandomChunks(builder, samples, rng);
        var peaks = builder.Build();

        Assert.Equal(NaivePeaks(samples, channels, samplesPerPixel), peaks.Data);
        Assert.Equal((frames + samplesPerPixel - 1) / samplesPerPixel, peaks.Length);
        Assert.Equal(frames, builder.FramesProcessed);
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Build_ZeroFrames_ReturnsEmptyWithoutThrowing(int seed)
    {
        var rng = new Random(seed);
        var channels = rng.Next(1, 9);
        var samplesPerPixel = rng.Next(1, 38);

        var builder = new PeakBuilder(SampleRate, channels, samplesPerPixel);
        builder.AddSamples(ReadOnlySpan<short>.Empty);
        var peaks = builder.Build();

        Assert.Equal(0, peaks.Length);
        Assert.Equal(0, builder.FramesProcessed);
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void BuildPyramid_AlignedFrames_EachLevelMatchesDirectReference(int seed)
    {
        var rng = new Random(seed);
        var channels = rng.Next(1, 9);
        var samplesPerPixel = rng.Next(1, 38);
        // Frames is a multiple of spp * 16, so every level k <= 4 covers whole pixels and the odd-carry path is not hit.
        var frames = samplesPerPixel * 16 * rng.Next(1, 3);
        var samples = RandomSamples(rng, frames * channels);

        var builder = new PeakBuilder(SampleRate, channels, samplesPerPixel);
        FeedInRandomChunks(builder, samples, rng);
        var pyramid = builder.BuildPyramid(5);

        Assert.Equal(5, pyramid.Levels.Count);
        for (var k = 0; k <= 4; k++)
        {
            var levelSpp = samplesPerPixel << k;
            Assert.Equal(levelSpp, pyramid.Levels[k].SamplesPerPixel);
            Assert.Equal(NaivePeaks(samples, channels, levelSpp), pyramid.Levels[k].Data);
        }
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void BuildPyramid_OddPixelCounts_EveryLevelKeepsGlobalExtremes(int seed)
    {
        var rng = new Random(seed);
        var channels = rng.Next(1, 9);
        var samplesPerPixel = rng.Next(1, 38);
        // Odd pixel count at the base forces the odd-carry path in Reduce2X at every level that has odd length.
        var pixels = (2 * rng.Next(0, 8)) + 1;
        var frames = rng.Next(((pixels - 1) * samplesPerPixel) + 1, (pixels * samplesPerPixel) + 1);
        var samples = RandomSamples(rng, frames * channels);

        var builder = new PeakBuilder(SampleRate, channels, samplesPerPixel);
        FeedInRandomChunks(builder, samples, rng);
        var pyramid = builder.BuildPyramid(rng.Next(1, 7));

        for (var c = 0; c < channels; c++)
        {
            var globalMin = short.MaxValue;
            var globalMax = short.MinValue;
            for (var f = 0; f < frames; f++)
            {
                globalMin = Math.Min(globalMin, samples[(f * channels) + c]);
                globalMax = Math.Max(globalMax, samples[(f * channels) + c]);
            }

            foreach (var level in pyramid.Levels)
            {
                var levelMin = short.MaxValue;
                var levelMax = short.MinValue;
                for (var p = 0; p < level.Length; p++)
                {
                    levelMin = Math.Min(levelMin, level.Min(p, c));
                    levelMax = Math.Max(levelMax, level.Max(p, c));
                }

                Assert.Equal(globalMin, levelMin);
                Assert.Equal(globalMax, levelMax);
            }
        }
    }

    private static short[] RandomSamples(Random rng, int count)
    {
        // Mix of runs: full-range uniform, constant runs, and extremes (MinValue / MaxValue only).
        var samples = new short[count];
        var position = 0;
        while (position < count)
        {
            var run = Math.Min(rng.Next(1, 25), count - position);
            switch (rng.Next(3))
            {
                case 0:
                {
                    for (var i = 0; i < run; i++)
                    {
                        samples[position + i] = (short)rng.Next(short.MinValue, short.MaxValue + 1);
                    }

                    break;
                }

                case 1:
                {
                    var value = (short)rng.Next(short.MinValue, short.MaxValue + 1);
                    Array.Fill(samples, value, position, run);
                    break;
                }

                default:
                {
                    for (var i = 0; i < run; i++)
                    {
                        samples[position + i] = rng.Next(2) == 0 ? short.MinValue : short.MaxValue;
                    }

                    break;
                }
            }

            position += run;
        }

        return samples;
    }

    private static void FeedInRandomChunks(PeakBuilder builder, short[] samples, Random rng)
    {
        // Chunk sizes 0..50 include empty spans and splits in the middle of a frame.
        builder.AddSamples(ReadOnlySpan<short>.Empty);
        var position = 0;
        while (position < samples.Length)
        {
            var count = Math.Min(rng.Next(0, 51), samples.Length - position);
            builder.AddSamples(samples.AsSpan(position, count));
            position += count;
        }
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
