using System.Buffers.Binary;

namespace WaveformPeaks.Tests;

public class WavReaderFormatMatrixTests
{
    private static AudioFormat ReadInto(Stream stream, List<short> samples) =>
        WavReader.Read(stream, (_, chunk) => samples.AddRange(chunk.ToArray()));

    private static byte[] Int16Bytes(params short[] values)
    {
        var bytes = new byte[values.Length * 2];
        for (var i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2), values[i]);
        }

        return bytes;
    }

    private static byte[] Int32Bytes(params int[] values)
    {
        var bytes = new byte[values.Length * 4];
        for (var i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i * 4), values[i]);
        }

        return bytes;
    }

    private static byte[] Float64Bytes(params double[] values)
    {
        var bytes = new byte[values.Length * 8];
        for (var i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan(i * 8), values[i]);
        }

        return bytes;
    }

    private static byte[] Int24Bytes(IEnumerable<int> values)
    {
        using var ms = new MemoryStream();
        foreach (var v in values)
        {
            ms.WriteByte((byte)v);
            ms.WriteByte((byte)(v >> 8));
            ms.WriteByte((byte)(v >> 16));
        }

        return ms.ToArray();
    }

    /// <summary>Full chunk: id, size, payload and the pad byte that follows an odd-sized payload.</summary>
    private static byte[] Chunk(string id, byte[] payload)
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms))
        {
            w.Write(System.Text.Encoding.ASCII.GetBytes(id));
            w.Write((uint)payload.Length);
            w.Write(payload);
            if (payload.Length % 2 == 1)
            {
                w.Write((byte)0);
            }
        }

        return ms.ToArray();
    }

    /// <summary>Chunk whose size field is written as <paramref name="declaredSize"/>, regardless of the payload length.</summary>
    private static byte[] RawChunk(string id, uint declaredSize, byte[] payload)
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms))
        {
            w.Write(System.Text.Encoding.ASCII.GetBytes(id));
            w.Write(declaredSize);
            w.Write(payload);
        }

        return ms.ToArray();
    }

    private static byte[] Riff(params byte[][] chunks)
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms))
        {
            w.Write("RIFF"u8);
            w.Write(0u);
            w.Write("WAVE"u8);
            foreach (var chunk in chunks)
            {
                w.Write(chunk);
            }
        }

        return ms.ToArray();
    }

    private static byte[] Fmt(ushort tag, ushort channels, int sampleRate, ushort bits)
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms))
        {
            w.Write(tag);
            w.Write(channels);
            w.Write(sampleRate);
            w.Write(sampleRate * channels * bits / 8);
            w.Write((ushort)(channels * bits / 8));
            w.Write(bits);
        }

        return ms.ToArray();
    }

    /// <summary>40-byte WAVE_FORMAT_EXTENSIBLE fmt payload whose sub-format GUID starts with <paramref name="subFormatTag"/>.</summary>
    private static byte[] ExtensibleFmt(ushort subFormatTag, ushort channels, int sampleRate, ushort bits)
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms))
        {
            w.Write((ushort)0xFFFE);
            w.Write(channels);
            w.Write(sampleRate);
            w.Write(sampleRate * channels * bits / 8);
            w.Write((ushort)(channels * bits / 8));
            w.Write(bits);
            w.Write((ushort)22);
            w.Write(bits);
            w.Write(3u);
            w.Write(subFormatTag);
            w.Write(new byte[] { 0x00, 0x00, 0x00, 0x00, 0x10, 0x00, 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71 });
        }

        return ms.ToArray();
    }

    [Fact]
    public void Read_Pcm32_TakesTopSixteenBits()
    {
        var wav = TestAudio.WavRaw(1, 32, 1, 8000, Int32Bytes(0x12345678, -1, int.MinValue, int.MaxValue));
        var samples = new List<short>();

        ReadInto(new MemoryStream(wav), samples);

        Assert.Equal(new short[] { 4660, -1, -32768, 32767 }, samples);
    }

    [Fact]
    public void Read_Float64_ScalesClampsAndMapsNaNToZero()
    {
        var wav = TestAudio.WavRaw(3, 64, 1, 8000, Float64Bytes(0.5, -1.0, 2.0, double.NaN, -3.0));
        var samples = new List<short>();

        var format = ReadInto(new MemoryStream(wav), samples);

        Assert.True(format.IsFloat);
        Assert.Equal(64, format.BitsPerSample);
        Assert.Equal(new short[] { 16384, -32767, 32767, 0, -32768 }, samples);
    }

    [Fact]
    public void Read_Extensible_Pcm16_IsDecoded()
    {
        var wav = Riff(
            Chunk("fmt ", ExtensibleFmt(subFormatTag: 0x0001, channels: 2, sampleRate: 44100, bits: 16)),
            Chunk("data", Int16Bytes(1, -1, 2, -2)));
        var samples = new List<short>();

        var format = ReadInto(new MemoryStream(wav), samples);

        Assert.Equal(new AudioFormat(44100, 2, 16, false), format);
        Assert.Equal(new short[] { 1, -1, 2, -2 }, samples);
    }

    [Fact]
    public void Read_Extensible_Float32_IsDecoded()
    {
        var wav = Riff(
            Chunk("fmt ", ExtensibleFmt(subFormatTag: 0x0003, channels: 1, sampleRate: 44100, bits: 32)),
            Chunk("data", TestAudio.Float32(1.0f)));
        var samples = new List<short>();

        var format = ReadInto(new MemoryStream(wav), samples);

        Assert.Equal(new AudioFormat(44100, 1, 32, true), format);
        Assert.Equal(new short[] { 32767 }, samples);
    }

    [Fact]
    public void Read_ReturnsAudioFormat()
    {
        var wav = TestAudio.Wav16([1, 2, 3], 1, 8000);

        var format = ReadInto(new MemoryStream(wav), []);

        Assert.Equal(new AudioFormat(8000, 1, 16, false), format);
    }

    [Fact]
    public void Read_OddSizedChunkBeforeData_NonSeekable_SkipsPadByte()
    {
        var samples = TestAudio.Sine(64, 1, 440, 8000);
        var wav = TestAudio.Wav16(samples, 1, 8000, withListChunk: true);
        var read = new List<short>();

        ReadInto(new TrickleStream(new MemoryStream(wav), 3), read);

        Assert.Equal(samples, read);
    }

    [Fact]
    public void Read_ShortReadsSplittingSamples_AreReassembled()
    {
        var values = Enumerable.Range(0, 100).Select(i => (i * 0x0F3A17) & 0xFFFFFF).ToArray();
        var wav = TestAudio.WavRaw(1, 24, 1, 8000, Int24Bytes(values));

        var expected = new List<short>();
        ReadInto(new MemoryStream(wav), expected);
        Assert.Equal(100, expected.Count);

        foreach (var maxRead in new[] { 1, 5 })
        {
            var read = new List<short>();
            ReadInto(new TrickleStream(new MemoryStream(wav), maxRead), read);
            Assert.Equal(expected, read);
        }
    }

    [Fact]
    public void Read_DataBeforeFmt_Throws()
    {
        var wav = Riff(Chunk("data", Int16Bytes(1, 2)));

        var ex = Assert.Throws<InvalidDataException>(() => ReadInto(new MemoryStream(wav), []));

        Assert.Contains("before fmt", ex.Message);
    }

    [Fact]
    public void Read_FmtTooSmall_Throws()
    {
        var wav = Riff(Chunk("fmt ", new byte[14]), Chunk("data", Int16Bytes(1)));

        var ex = Assert.Throws<InvalidDataException>(() => ReadInto(new MemoryStream(wav), []));

        Assert.Contains("too small", ex.Message);
    }

    [Fact]
    public void Read_NoDataChunk_Throws()
    {
        var wav = Riff(Chunk("fmt ", Fmt(1, 1, 8000, 16)));

        var ex = Assert.Throws<InvalidDataException>(() => ReadInto(new MemoryStream(wav), []));

        Assert.Contains("no data chunk", ex.Message);
    }

    [Fact]
    public void Read_TruncatedRiffHeader_Throws()
    {
        var wav = "RIFF\0\0\0\0"u8.ToArray();

        Assert.Throws<InvalidDataException>(() => ReadInto(new MemoryStream(wav), []));
    }

    [Fact]
    public void Read_DeclaredDataSizeLargerThanStream_ReturnsAvailableSamples()
    {
        var wav = Riff(
            Chunk("fmt ", Fmt(1, 1, 8000, 16)),
            RawChunk("data", 1000, Int16Bytes(Enumerable.Range(1, 10).Select(i => (short)i).ToArray())));
        var samples = new List<short>();

        ReadInto(new MemoryStream(wav), samples);

        Assert.Equal(Enumerable.Range(1, 10).Select(i => (short)i), samples);
    }

    [Fact]
    public void Read_TrailingPartialSample_IsDropped()
    {
        var wav = TestAudio.WavRaw(1, 16, 1, 8000, [0x01, 0x00, 0x02, 0x00, 0x03]);
        var samples = new List<short>();

        ReadInto(new MemoryStream(wav), samples);

        Assert.Equal(new short[] { 1, 2 }, samples);
    }

    [Fact]
    public void Read_Float32Bits64Mismatch_NotSupported()
    {
        var pcmAs64 = TestAudio.WavRaw(1, 64, 1, 8000, new byte[16]);
        var floatAs16 = TestAudio.WavRaw(3, 16, 1, 8000, new byte[4]);

        Assert.Throws<NotSupportedException>(() => ReadInto(new MemoryStream(pcmAs64), []));
        Assert.Throws<NotSupportedException>(() => ReadInto(new MemoryStream(floatAs16), []));
    }

    [Fact]
    public void Read_ZeroChannels_Throws()
    {
        var wav = TestAudio.WavRaw(1, 16, 0, 8000, [0x01, 0x00]);

        Assert.Throws<InvalidDataException>(() => ReadInto(new MemoryStream(wav), []));
    }
}
