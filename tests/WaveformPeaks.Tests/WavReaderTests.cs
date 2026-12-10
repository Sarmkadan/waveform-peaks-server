namespace WaveformPeaks.Tests;

public class WavReaderTests
{
    private static (AudioFormat Format, short[] Samples) ReadAll(Stream s)
    {
        var all = new List<short>();
        var f = WavReader.Read(s, (_, chunk) => all.AddRange(chunk.ToArray()));
        return (f, all.ToArray());
    }

    [Fact]
    public void Read_Pcm16WithExtraChunk_ReturnsSamples()
    {
        var samples = TestAudio.Sine(500, 2, 300, 16000);
        var (format, read) = ReadAll(new MemoryStream(TestAudio.Wav16(samples, 2, 16000, withListChunk: true)));

        Assert.Equal(new AudioFormat(16000, 2, 16, false), format);
        Assert.Equal(samples, read);
    }

    [Fact]
    public void Read_NonSeekableStreamingSize_ReadsUntilEof()
    {
        var samples = TestAudio.Sine(3001, 1, 300, 8000);
        var wav = TestAudio.Wav16(samples, 1, 8000, streamingSize: true);
        var (_, read) = ReadAll(new TrickleStream(new MemoryStream(wav), 333));
        Assert.Equal(samples, read);
    }

    [Fact]
    public void Read_Pcm8Unsigned_ConvertsToSigned16()
    {
        var (_, read) = ReadAll(new MemoryStream(TestAudio.WavRaw(1, 8, 1, 8000, [0, 128, 255])));
        Assert.Equal(new short[] { -32768, 0, 32512 }, read);
    }

    [Fact]
    public void Read_Pcm24_TakesTopSixteenBits()
    {
        var (_, read) = ReadAll(new MemoryStream(TestAudio.WavRaw(1, 24, 1, 8000, [0xAA, 0x34, 0x12, 0x00, 0x00, 0x80])));
        Assert.Equal(new short[] { 0x1234, short.MinValue }, read);
    }

    [Fact]
    public void Read_Float32_ScalesAndClamps()
    {
        var (format, read) = ReadAll(new MemoryStream(TestAudio.WavRaw(3, 32, 1, 8000, TestAudio.Float32(0.5f, -1f, 2f, float.NaN))));
        Assert.True(format.IsFloat);
        Assert.Equal(new short[] { 16384, -32767, 32767, 0 }, read);
    }

    [Fact]
    public void Read_NotRiff_Throws()
    {
        Assert.Throws<InvalidDataException>(() => ReadAll(new MemoryStream(new byte[64])));
    }

    [Fact]
    public void Read_Adpcm_IsNotSupported()
    {
        Assert.Throws<NotSupportedException>(() => ReadAll(new MemoryStream(TestAudio.WavRaw(2, 4, 1, 8000, [1, 2]))));
    }
}
