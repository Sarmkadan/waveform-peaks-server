namespace WaveformPeaks;

/// <summary>
/// Streaming min/max accumulator. Feed interleaved 16-bit PCM frames in chunks of any size,
/// then call <see cref="Build"/> or <see cref="BuildPyramid"/>.
/// </summary>
public sealed class PeakBuilder
{
    private readonly short[] _min;
    private readonly short[] _max;
    private readonly short[] _frame;
    private readonly List<short> _output = [];
    private int _channelCursor;
    private int _framesInPixel;
    private bool _finished;

    /// <summary>Creates a builder.</summary>
    public PeakBuilder(int sampleRate, int channels, int samplesPerPixel)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(sampleRate, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(samplesPerPixel, 1);
        SampleRate = sampleRate;
        Channels = channels;
        SamplesPerPixel = samplesPerPixel;
        _min = new short[channels];
        _max = new short[channels];
        _frame = new short[channels];
        ResetPixel();
    }

    /// <summary>Gets the sample rate.</summary>
    public int SampleRate { get; }

    /// <summary>Gets the channel count.</summary>
    public int Channels { get; }

    /// <summary>Gets the base samples-per-pixel value.</summary>
    public int SamplesPerPixel { get; }

    /// <summary>Gets the total number of complete frames consumed so far.</summary>
    public long FramesProcessed { get; private set; }

    /// <summary>
    /// Gets the number of samples in a trailing incomplete frame. They are excluded from every peak and
    /// from <see cref="FramesProcessed"/>. Zero when the input ended on a frame boundary.
    /// </summary>
    public int DroppedSamples => _channelCursor;

    /// <summary>
    /// Adds interleaved samples. Chunks may split frames; the channel position carries over between calls.
    /// </summary>
    public void AddSamples(ReadOnlySpan<short> interleaved)
    {
        if (_finished)
        {
            throw new InvalidOperationException("The builder has already been finalized.");
        }

        foreach (var sample in interleaved)
        {
            _frame[_channelCursor] = sample;
            if (++_channelCursor == Channels)
            {
                _channelCursor = 0;
                FoldFrame();
                FramesProcessed++;
                if (++_framesInPixel == SamplesPerPixel)
                {
                    FlushPixel();
                }
            }
        }
    }

    /// <summary>
    /// Finalizes the stream (emitting a trailing partial pixel) and returns the base level at 16 bits.
    /// </summary>
    public PeakData Build()
    {
        if (!_finished)
        {
            if (_framesInPixel > 0)
            {
                FlushPixel();
            }

            _finished = true;
        }

        return new PeakData(SampleRate, SamplesPerPixel, Channels, 16, [.. _output]);
    }

    /// <summary>
    /// Finalizes the stream and returns a pyramid of up to <paramref name="levelCount"/> levels.
    /// </summary>
    public PeakPyramid BuildPyramid(int levelCount) => PeakPyramid.FromBase(Build(), levelCount, FramesProcessed);

    private void FoldFrame()
    {
        for (var c = 0; c < Channels; c++)
        {
            var sample = _frame[c];
            if (sample < _min[c])
            {
                _min[c] = sample;
            }

            if (sample > _max[c])
            {
                _max[c] = sample;
            }
        }
    }

    private void FlushPixel()
    {
        for (var c = 0; c < Channels; c++)
        {
            _output.Add(_min[c]);
            _output.Add(_max[c]);
        }

        ResetPixel();
    }

    private void ResetPixel()
    {
        _framesInPixel = 0;
        Array.Fill(_min, short.MaxValue);
        Array.Fill(_max, short.MinValue);
    }
}
