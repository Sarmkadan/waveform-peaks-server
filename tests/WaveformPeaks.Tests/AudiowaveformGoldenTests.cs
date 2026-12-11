using System.Buffers.Binary;

namespace WaveformPeaks.Tests;

/// <summary>
/// Byte compatibility with BBC audiowaveform 1.10.1 (built from the bbc/audiowaveform tag 1.10.1).
/// The golden files in Golden/ were produced from a 1 s, 8 kHz 440 Hz sine written by <c>TestAudio.Sine</c> and
/// <c>TestAudio.Wav16</c> (the same PCM these tests regenerate):
/// <code>
/// audiowaveform -i sine440_8k_mono.wav   -o sine440_8k_mono_z256_b8.dat   -z 256 -b 8
/// audiowaveform -i sine440_8k_mono.wav   -o sine440_8k_mono_z256_b16.dat  -z 256 -b 16
/// audiowaveform -i sine440_8k_stereo.wav -o sine440_8k_stereo_z256_b8.dat  -z 256 -b 8  --split-channels
/// audiowaveform -i sine440_8k_stereo.wav -o sine440_8k_stereo_z256_b16.dat -z 256 -b 16 --split-channels
/// </code>
/// Notes on the inputs and outputs:
/// <list type="bullet">
/// <item><description>Stereo needs <c>--split-channels</c>; without it audiowaveform mixes down to one channel.</description></item>
/// <item><description><c>TestAudio.Sine</c> gives channel 2 half the amplitude of channel 1 (0.5 and 0.25).</description></item>
/// <item><description>audiowaveform writes version 1 for mono and version 2 for multi-channel data. <see cref="PeakFile.ToBytes"/>
/// always writes version 2, so the mono comparison rewrites the expected output as version 1 (see <see cref="ToVersion1"/>).</description></item>
/// </list>
/// </summary>
public class AudiowaveformGoldenTests
{
    private const int SampleRate = 8000;
    private const int Frames = 8000;
    private const int SamplesPerPixel = 256;

    [Theory]
    [InlineData(1, 8)]
    [InlineData(1, 16)]
    [InlineData(2, 8)]
    [InlineData(2, 16)]
    public void Parse_ReadsAudiowaveformGolden(int channels, int bits)
    {
        var level = PeakFile.Parse(ReadGolden(channels, bits));

        Assert.Equal(SampleRate, level.SampleRate);
        Assert.Equal(SamplesPerPixel, level.SamplesPerPixel);
        Assert.Equal(channels, level.Channels);
        Assert.Equal(bits, level.Bits);
        // 8000 frames / 256 samples per pixel = 31.25, so the trailing partial pixel is included.
        Assert.Equal(32, level.Length);
    }

    [Theory]
    [InlineData(1, 8)]
    [InlineData(1, 16)]
    [InlineData(2, 8)]
    [InlineData(2, 16)]
    public void FromWav_ReproducesAudiowaveformGoldenBytes(int channels, int bits)
    {
        var wav = TestAudio.Wav16(TestAudio.Sine(Frames, channels, 440, SampleRate), channels, SampleRate);
        var options = new PeakGenerationOptions { BaseSamplesPerPixel = SamplesPerPixel, Levels = 1, Bits = bits };

        var pyramid = PeakGenerator.FromWav(new MemoryStream(wav), options);
        var actual = PeakFile.ToBytes(pyramid.Base);
        if (channels == 1)
        {
            actual = ToVersion1(actual);
        }

        Assert.Equal(ReadGolden(channels, bits), actual);
    }

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    public void ZeroLengthLevel_RoundTrips(int bits)
    {
        var level = new PeakData(SampleRate, SamplesPerPixel, 2, 16, []);

        var converted = level.ToBits(bits);
        var bytes = PeakFile.ToBytes(converted);
        Assert.Equal(PeakFile.HeaderSizeV2, bytes.Length);

        var read = PeakFile.Parse(bytes);
        Assert.Equal(0, read.Length);
        Assert.Equal(2, read.Channels);
        Assert.Equal(bits, read.Bits);
        Assert.Empty(read.Data);
    }

    private static byte[] ReadGolden(int channels, int bits) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Golden", GoldenName(channels, bits)));

    private static string GoldenName(int channels, int bits) =>
        $"sine440_8k_{(channels == 1 ? "mono" : "stereo")}_z256_b{bits}.dat";

    /// <summary>Rewrites a version 2 mono file as version 1: same flags, rate, samples-per-pixel, length and body, no channels field.</summary>
    private static byte[] ToVersion1(byte[] version2)
    {
        var version1 = new byte[PeakFile.HeaderSizeV1 + version2.Length - PeakFile.HeaderSizeV2];
        BinaryPrimitives.WriteInt32LittleEndian(version1, 1);
        version2.AsSpan(4, 16).CopyTo(version1.AsSpan(4));
        version2.AsSpan(PeakFile.HeaderSizeV2).CopyTo(version1.AsSpan(PeakFile.HeaderSizeV1));
        return version1;
    }
}
