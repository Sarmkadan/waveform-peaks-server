namespace WaveformPeaks.Tests;

public class PeakBuilderTests
{
    [Fact]
    public void Build_MonoKnownSamples_ComputesMinMaxPerPixel()
    {
        var b = new PeakBuilder(8000, 1, 4);
        b.AddSamples([1, -5, 3, 2, 10, 0, -1, 7, 4]);
        var peaks = b.Build();

        Assert.Equal(3, peaks.Length);
        Assert.Equal(new short[] { -5, 3, -1, 10, 4, 4 }, peaks.Data);
        Assert.Equal(9, b.FramesProcessed);
    }

    [Fact]
    public void AddSamples_ChunksSplittingFrames_MatchesSingleCall()
    {
        var samples = TestAudio.Sine(1000, 2, 440, 44100);
        var whole = new PeakBuilder(44100, 2, 64);
        whole.AddSamples(samples);
        var chunked = new PeakBuilder(44100, 2, 64);
        for (var i = 0; i < samples.Length; i += 7)
        {
            chunked.AddSamples(samples.AsSpan(i, Math.Min(7, samples.Length - i)));
        }

        Assert.Equal(whole.Build().Data, chunked.Build().Data);
    }

    [Fact]
    public void Build_Stereo_KeepsChannelsSeparate()
    {
        var b = new PeakBuilder(8000, 2, 2);
        b.AddSamples([100, -1, -100, 1]);
        var peaks = b.Build();

        Assert.Equal(-100, peaks.Min(0, 0));
        Assert.Equal(100, peaks.Max(0, 0));
        Assert.Equal(-1, peaks.Min(0, 1));
        Assert.Equal(1, peaks.Max(0, 1));
    }

    [Fact]
    public void Build_StereoTrailingPartialFrame_IsExcludedFromPeaks()
    {
        var b = new PeakBuilder(8000, 2, 4);
        b.AddSamples([100, -100, 100, -100, 100, -100, 100, -100, 30000]);
        var peaks = b.Build();

        Assert.DoesNotContain((short)30000, peaks.Data);
        Assert.Equal(4, b.FramesProcessed);
        Assert.Equal(1, b.DroppedSamples);
        Assert.Equal(100, peaks.Max(0, 0));
        Assert.Equal(-100, peaks.Min(0, 1));
    }

    [Fact]
    public void Build_MonoInput_HasNoDroppedSamples()
    {
        var b = new PeakBuilder(8000, 1, 4);
        b.AddSamples([1, -5, 3, 2, 10]);
        b.Build();

        Assert.Equal(0, b.DroppedSamples);
        Assert.Equal(5, b.FramesProcessed);
    }

    [Fact]
    public void AddSamples_AfterBuild_Throws()
    {
        var b = new PeakBuilder(8000, 1, 2);
        b.Build();
        Assert.Throws<InvalidOperationException>(() => b.AddSamples([1]));
    }

    [Fact]
    public void BuildPyramid_ReducesByTwoUntilSinglePixel()
    {
        var b = new PeakBuilder(8000, 1, 10);
        b.AddSamples(TestAudio.Sine(100, 1, 50, 8000));
        var pyramid = b.BuildPyramid(10);

        Assert.Equal(new[] { 10, 20, 40, 80, 160 }, pyramid.Levels.Select(l => l.SamplesPerPixel));
        Assert.Equal(new[] { 10, 5, 3, 2, 1 }, pyramid.Levels.Select(l => l.Length));
    }

    [Fact]
    public void Reduce2X_MatchesDirectBuildAtDoubleResolution()
    {
        var samples = TestAudio.Sine(4096, 2, 123, 22050, 0.9);
        var fine = new PeakBuilder(22050, 2, 32);
        fine.AddSamples(samples);
        var coarse = new PeakBuilder(22050, 2, 64);
        coarse.AddSamples(samples);

        Assert.Equal(coarse.Build().Data, fine.Build().Reduce2X().Data);
    }

    [Fact]
    public void Reduce2X_OddLength_CarriesLastPixel()
    {
        var level = new PeakData(8000, 1, 1, 16, [-1, 1, -3, 2, -7, 9]);
        var reduced = level.Reduce2X();
        Assert.Equal(new short[] { -3, 2, -7, 9 }, reduced.Data);
    }

    [Fact]
    public void ToBits_SixteenToEight_KeepsHighByte()
    {
        var level = new PeakData(8000, 1, 1, 16, [short.MinValue, short.MaxValue]);
        var eight = level.ToBits(8);
        Assert.Equal(new short[] { -128, 127 }, eight.Data);
        Assert.Equal(8, eight.Bits);
    }
}
