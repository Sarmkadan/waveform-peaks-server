using System.Buffers.Binary;

namespace WaveformPeaks.Tests;

internal static class TestAudio
{
    public static short[] Sine(int frames, int channels, double frequency, int sampleRate, double amplitude = 0.5)
    {
        var data = new short[frames * channels];
        for (var i = 0; i < frames; i++)
        {
            for (var c = 0; c < channels; c++)
            {
                var a = amplitude / (c + 1);
                data[(i * channels) + c] = (short)Math.Round(Math.Sin(2 * Math.PI * frequency * i / sampleRate) * a * 32767);
            }
        }

        return data;
    }

    public static byte[] Wav16(short[] interleaved, int channels, int sampleRate, bool withListChunk = false, bool streamingSize = false)
    {
        var dataBytes = interleaved.Length * 2;
        var extra = withListChunk ? 8 + 5 + 1 : 0;
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8);
        w.Write(streamingSize ? uint.MaxValue : (uint)(36 + extra + dataBytes));
        w.Write("WAVE"u8);
        w.Write("fmt "u8);
        w.Write(16);
        w.Write((short)1);
        w.Write((short)channels);
        w.Write(sampleRate);
        w.Write(sampleRate * channels * 2);
        w.Write((short)(channels * 2));
        w.Write((short)16);
        if (withListChunk)
        {
            w.Write("LIST"u8);
            w.Write(5);
            w.Write("abcde"u8);
            w.Write((byte)0);
        }

        w.Write("data"u8);
        w.Write(streamingSize ? uint.MaxValue : (uint)dataBytes);
        foreach (var s in interleaved)
        {
            w.Write(s);
        }

        return ms.ToArray();
    }

    public static byte[] WavRaw(int formatTag, int bits, int channels, int sampleRate, byte[] data)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8);
        w.Write(36 + data.Length);
        w.Write("WAVE"u8);
        w.Write("fmt "u8);
        w.Write(16);
        w.Write((short)formatTag);
        w.Write((short)channels);
        w.Write(sampleRate);
        w.Write(sampleRate * channels * bits / 8);
        w.Write((short)(channels * bits / 8));
        w.Write((short)bits);
        w.Write("data"u8);
        w.Write(data.Length);
        w.Write(data);
        return ms.ToArray();
    }

    public static byte[] Float32(params float[] values)
    {
        var bytes = new byte[values.Length * 4];
        for (var i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 4), values[i]);
        }

        return bytes;
    }
}

/// <summary>Stream wrapper that hides seeking and returns short reads, like a process pipe.</summary>
internal sealed class TrickleStream(Stream inner, int maxRead) : Stream
{
    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override void Flush()
    {
    }

    public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, Math.Min(count, maxRead));

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
