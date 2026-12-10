using System.Buffers.Binary;

namespace WaveformPeaks.Tests;

public class PeakFileTests
{
    [Fact]
    public void ToBytes_SixteenBit_MatchesSpecByteForByte()
    {
        var level = new PeakData(44100, 512, 1, 16, [-2, 3, -256, 257]);
        var bytes = PeakFile.ToBytes(level);

        byte[] expected =
        [
            2, 0, 0, 0,
            0, 0, 0, 0,
            0x44, 0xAC, 0, 0,
            0, 2, 0, 0,
            2, 0, 0, 0,
            1, 0, 0, 0,
            0xFE, 0xFF, 3, 0, 0x00, 0xFF, 0x01, 0x01,
        ];
        Assert.Equal(expected, bytes);
    }

    [Fact]
    public void ToBytes_EightBit_SetsFlagAndUsesSignedBytes()
    {
        var level = new PeakData(48000, 256, 2, 8, [-128, 127, -1, 1]);
        var bytes = PeakFile.ToBytes(level);

        Assert.Equal(PeakFile.HeaderSizeV2 + 4, bytes.Length);
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)));
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(16)));
        Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(20)));
        Assert.Equal(new byte[] { 0x80, 0x7F, 0xFF, 0x01 }, bytes[24..]);
    }

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    public void WriteRead_RoundTrips(int bits)
    {
        var b = new PeakBuilder(44100, 2, 256);
        b.AddSamples(TestAudio.Sine(10000, 2, 440, 44100));
        var level = b.Build().ToBits(bits);

        using var ms = new MemoryStream();
        PeakFile.Write(ms, level);
        ms.Position = 0;
        var read = PeakFile.Read(ms);

        Assert.Equal(level.Data, read.Data);
        Assert.Equal(bits, read.Bits);
        Assert.Equal(2, read.Channels);
        Assert.Equal(256, read.SamplesPerPixel);
        Assert.Equal(44100, read.SampleRate);
    }

    [Fact]
    public void Parse_Version1_IsMono()
    {
        var bytes = new byte[20 + 4];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 0);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), 8000);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), 64);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), 1);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(20), -10);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(22), 20);

        var level = PeakFile.Parse(bytes);
        Assert.Equal(1, level.Channels);
        Assert.Equal(new short[] { -10, 20 }, level.Data);
    }

    [Fact]
    public void Parse_TruncatedBody_Throws()
    {
        var bytes = PeakFile.ToBytes(new PeakData(8000, 64, 1, 16, [1, 2, 3, 4]));
        Assert.Throws<InvalidDataException>(() => PeakFile.Parse(bytes.AsSpan(0, bytes.Length - 1)));
    }

    [Fact]
    public void Parse_UnknownVersion_Throws()
    {
        var bytes = PeakFile.ToBytes(new PeakData(8000, 64, 1, 16, [1, 2]));
        bytes[0] = 3;
        Assert.Throws<InvalidDataException>(() => PeakFile.Parse(bytes));
    }
}
