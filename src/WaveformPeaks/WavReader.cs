using System.Buffers.Binary;

namespace WaveformPeaks;

/// <summary>Format of a decoded audio stream.</summary>
public sealed record AudioFormat(int SampleRate, int Channels, int BitsPerSample, bool IsFloat);

/// <summary>
/// Sequential RIFF/WAVE reader. Works on non-seekable streams (for example an ffmpeg pipe) and
/// converts PCM 8/16/24/32-bit integer and 32/64-bit float to interleaved 16-bit samples.
/// </summary>
public static class WavReader
{
    private const int ChunkBytes = 64 * 1024;
    private const int MaxFmtChunkBytes = 4096;

    /// <summary>
    /// Reads the stream and invokes <paramref name="onSamples"/> with chunks of interleaved 16-bit samples.
    /// A data chunk size of 0 or 0xFFFFFFFF is treated as "read until end of stream".
    /// </summary>
    public static AudioFormat Read(Stream stream, Action<AudioFormat, ReadOnlySpan<short>> onSamples)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(onSamples);
        Span<byte> header = stackalloc byte[12];
        ReadExact(stream, header);
        if (!header[..4].SequenceEqual("RIFF"u8) || !header[8..12].SequenceEqual("WAVE"u8))
        {
            throw new InvalidDataException("Not a RIFF/WAVE stream.");
        }

        AudioFormat? format = null;
        Span<byte> chunkHeader = stackalloc byte[8];
        while (true)
        {
            if (!TryReadExact(stream, chunkHeader))
            {
                throw new InvalidDataException("WAVE stream has no data chunk.");
            }

            var id = chunkHeader[..4];
            var size = BinaryPrimitives.ReadUInt32LittleEndian(chunkHeader[4..]);
            if (id.SequenceEqual("fmt "u8))
            {
                if (size < 16)
                {
                    throw new InvalidDataException("fmt chunk too small.");
                }

                if (size > MaxFmtChunkBytes)
                {
                    throw new InvalidDataException("fmt chunk too large.");
                }

                var fmt = new byte[size];
                ReadExact(stream, fmt);
                format = ParseFormat(fmt);
                SkipPadding(stream, size);
            }
            else if (id.SequenceEqual("data"u8))
            {
                if (format is null)
                {
                    throw new InvalidDataException("data chunk appears before fmt chunk.");
                }

                long? remaining = size is 0 or uint.MaxValue ? null : size;
                ReadData(stream, format, remaining, onSamples);
                return format;
            }
            else
            {
                Skip(stream, size + (size & 1));
            }
        }
    }

    private static AudioFormat ParseFormat(ReadOnlySpan<byte> fmt)
    {
        var tag = BinaryPrimitives.ReadUInt16LittleEndian(fmt);
        var channels = BinaryPrimitives.ReadUInt16LittleEndian(fmt[2..]);
        var rate = BinaryPrimitives.ReadInt32LittleEndian(fmt[4..]);
        var bits = BinaryPrimitives.ReadUInt16LittleEndian(fmt[14..]);
        if (tag == 0xFFFE && fmt.Length >= 26)
        {
            tag = BinaryPrimitives.ReadUInt16LittleEndian(fmt[24..]);
        }

        var isFloat = tag == 3;
        if (tag is not (1 or 3))
        {
            throw new NotSupportedException($"Unsupported WAVE format tag 0x{tag:X4}.");
        }

        if (channels < 1 || rate < 1)
        {
            throw new InvalidDataException("Invalid channel count or sample rate.");
        }

        var valid = isFloat ? bits is 32 or 64 : bits is 8 or 16 or 24 or 32;
        if (!valid)
        {
            throw new NotSupportedException($"Unsupported bit depth {bits}.");
        }

        return new AudioFormat(rate, channels, bits, isFloat);
    }

    private static void ReadData(Stream stream, AudioFormat format, long? remaining, Action<AudioFormat, ReadOnlySpan<short>> onSamples)
    {
        var bytesPerSample = format.BitsPerSample / 8;
        var buffer = new byte[ChunkBytes - (ChunkBytes % bytesPerSample)];
        var samples = new short[buffer.Length / bytesPerSample];
        var carry = 0;
        while (remaining is null || remaining > 0)
        {
            var want = buffer.Length - carry;
            if (remaining is { } r)
            {
                want = (int)Math.Min(want, r);
            }

            var read = stream.Read(buffer, carry, want);
            if (read == 0)
            {
                break;
            }

            remaining -= read;
            var available = carry + read;
            var whole = available / bytesPerSample;
            for (var i = 0; i < whole; i++)
            {
                samples[i] = Convert(buffer.AsSpan(i * bytesPerSample, bytesPerSample), format);
            }

            if (whole > 0)
            {
                onSamples(format, samples.AsSpan(0, whole));
            }

            carry = available - (whole * bytesPerSample);
            if (carry > 0)
            {
                buffer.AsSpan(whole * bytesPerSample, carry).CopyTo(buffer);
            }
        }
    }

    private static short Convert(ReadOnlySpan<byte> s, AudioFormat format)
    {
        if (format.IsFloat)
        {
            var v = format.BitsPerSample == 32
                ? BinaryPrimitives.ReadSingleLittleEndian(s)
                : BinaryPrimitives.ReadDoubleLittleEndian(s);
            if (double.IsNaN(v))
            {
                return 0;
            }

            return (short)Math.Clamp(Math.Round(v * 32767.0), short.MinValue, short.MaxValue);
        }

        return format.BitsPerSample switch
        {
            8 => (short)((s[0] - 128) << 8),
            16 => BinaryPrimitives.ReadInt16LittleEndian(s),
            24 => (short)(s[1] | (s[2] << 8)),
            _ => (short)(BinaryPrimitives.ReadInt32LittleEndian(s) >> 16),
        };
    }

    private static void SkipPadding(Stream stream, uint size)
    {
        if ((size & 1) == 1)
        {
            Skip(stream, 1);
        }
    }

    private static void Skip(Stream stream, long count)
    {
        if (stream.CanSeek)
        {
            if (stream.Position + count > stream.Length)
            {
                throw new InvalidDataException("Unexpected end of WAVE stream.");
            }

            stream.Seek(count, SeekOrigin.Current);
            return;
        }

        var scratch = new byte[Math.Min(count, 8192)];
        while (count > 0)
        {
            var read = stream.Read(scratch, 0, (int)Math.Min(count, scratch.Length));
            if (read == 0)
            {
                throw new InvalidDataException("Unexpected end of WAVE stream.");
            }

            count -= read;
        }
    }

    private static void ReadExact(Stream stream, Span<byte> buffer)
    {
        if (!TryReadExact(stream, buffer))
        {
            throw new InvalidDataException("Unexpected end of WAVE stream.");
        }
    }

    private static bool TryReadExact(Stream stream, Span<byte> buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = stream.Read(buffer[total..]);
            if (read == 0)
            {
                return false;
            }

            total += read;
        }

        return true;
    }
}
