namespace WaveformPeaks;

/// <summary>
/// One resolution level of waveform peaks: interleaved (min, max) pairs per channel per pixel,
/// matching the data layout of the audiowaveform .dat format.
/// </summary>
public sealed class PeakData
{
    /// <summary>
    /// Creates a peak level. Values must fit into the given bit depth.
    /// </summary>
    public PeakData(int sampleRate, int samplesPerPixel, int channels, int bits, short[] data)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(sampleRate, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(samplesPerPixel, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);
        ArgumentNullException.ThrowIfNull(data);
        if (bits is not (8 or 16))
        {
            throw new ArgumentOutOfRangeException(nameof(bits), bits, "Bit depth must be 8 or 16.");
        }

        if (data.Length % (2 * channels) != 0)
        {
            throw new ArgumentException("Data length must be a multiple of 2 * channels.", nameof(data));
        }

        SampleRate = sampleRate;
        SamplesPerPixel = samplesPerPixel;
        Channels = channels;
        Bits = bits;
        Data = data;
    }

    /// <summary>Gets the sample rate of the source audio.</summary>
    public int SampleRate { get; }

    /// <summary>Gets the number of source frames represented by one pixel.</summary>
    public int SamplesPerPixel { get; }

    /// <summary>Gets the number of channels.</summary>
    public int Channels { get; }

    /// <summary>Gets the bit depth of the stored values (8 or 16).</summary>
    public int Bits { get; }

    /// <summary>Gets the raw interleaved data: pixel-major, then channel, then (min, max).</summary>
    public short[] Data { get; }

    /// <summary>Gets the number of pixels.</summary>
    public int Length => Data.Length / (2 * Channels);

    /// <summary>Gets the minimum value for a pixel and channel.</summary>
    public short Min(int pixel, int channel = 0) => Data[((pixel * Channels) + channel) * 2];

    /// <summary>Gets the maximum value for a pixel and channel.</summary>
    public short Max(int pixel, int channel = 0) => Data[(((pixel * Channels) + channel) * 2) + 1];

    /// <summary>
    /// Converts the level to another bit depth. 16 to 8 bits divides by 256 and truncates toward zero, as audiowaveform does
    /// (so -16200 becomes -63, not -64); 8 to 16 bits shifts left.
    /// </summary>
    public PeakData ToBits(int bits)
    {
        if (bits == Bits)
        {
            return this;
        }

        if (bits is not (8 or 16))
        {
            throw new ArgumentOutOfRangeException(nameof(bits), bits, "Bit depth must be 8 or 16.");
        }

        var converted = new short[Data.Length];
        for (var i = 0; i < Data.Length; i++)
        {
            converted[i] = bits == 8 ? (short)(Data[i] / 256) : (short)(Data[i] << 8);
        }

        return new PeakData(SampleRate, SamplesPerPixel, Channels, bits, converted);
    }

    /// <summary>
    /// Returns a new level reduced by a factor of two: each output pixel is the min of mins and max of maxes
    /// of two adjacent input pixels. A trailing odd pixel is carried over as-is.
    /// </summary>
    public PeakData Reduce2X()
    {
        var length = Length;
        var outLength = (length + 1) / 2;
        var stride = 2 * Channels;
        var output = new short[outLength * stride];
        for (var p = 0; p < outLength; p++)
        {
            var a = 2 * p;
            var b = a + 1;
            for (var c = 0; c < Channels; c++)
            {
                var min = Min(a, c);
                var max = Max(a, c);
                if (b < length)
                {
                    min = Math.Min(min, Min(b, c));
                    max = Math.Max(max, Max(b, c));
                }

                output[(p * stride) + (2 * c)] = min;
                output[(p * stride) + (2 * c) + 1] = max;
            }
        }

        return new PeakData(SampleRate, SamplesPerPixel * 2, Channels, Bits, output);
    }

    /// <summary>
    /// Returns a copy of the pixels in <c>[startPixel, startPixel + count)</c>.
    /// </summary>
    public PeakData Slice(int startPixel, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(startPixel);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (startPixel + count > Length)
        {
            throw new ArgumentOutOfRangeException(nameof(count), "Slice exceeds the level length.");
        }

        var stride = 2 * Channels;
        var slice = Data.AsSpan(startPixel * stride, count * stride).ToArray();
        return new PeakData(SampleRate, SamplesPerPixel, Channels, Bits, slice);
    }
}
