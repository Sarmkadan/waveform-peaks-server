using System.Buffers.Binary;

namespace WaveformPeaks;

/// <summary>
/// Reads and writes the BBC audiowaveform binary .dat format (version 1 and 2 read, version 2 written).
/// All header fields are little-endian 32-bit integers.
/// </summary>
public static class PeakFile
{
    /// <summary>Flag bit set when the data is stored as 8-bit values.</summary>
    public const uint Flag8Bit = 0x1;

    /// <summary>Header size of a version 2 file in bytes.</summary>
    public const int HeaderSizeV2 = 24;

    /// <summary>Header size of a version 1 file in bytes.</summary>
    public const int HeaderSizeV1 = 20;

    /// <summary>Writes a level as a version 2 .dat file.</summary>
    public static void Write(Stream stream, PeakData peaks)
    {
        ArgumentNullException.ThrowIfNull(stream);
        stream.Write(ToBytes(peaks));
    }

    /// <summary>Serializes a level as a version 2 .dat file.</summary>
    public static byte[] ToBytes(PeakData peaks)
    {
        ArgumentNullException.ThrowIfNull(peaks);
        var valueSize = peaks.Bits == 8 ? 1 : 2;
        var buffer = new byte[HeaderSizeV2 + (peaks.Data.Length * valueSize)];
        var span = buffer.AsSpan();
        BinaryPrimitives.WriteInt32LittleEndian(span[0..], 2);
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..], peaks.Bits == 8 ? Flag8Bit : 0u);
        BinaryPrimitives.WriteInt32LittleEndian(span[8..], peaks.SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(span[12..], peaks.SamplesPerPixel);
        BinaryPrimitives.WriteUInt32LittleEndian(span[16..], (uint)peaks.Length);
        BinaryPrimitives.WriteInt32LittleEndian(span[20..], peaks.Channels);
        var body = span[HeaderSizeV2..];
        if (valueSize == 1)
        {
            for (var i = 0; i < peaks.Data.Length; i++)
            {
                body[i] = unchecked((byte)(sbyte)peaks.Data[i]);
            }
        }
        else
        {
            for (var i = 0; i < peaks.Data.Length; i++)
            {
                BinaryPrimitives.WriteInt16LittleEndian(body[(i * 2)..], peaks.Data[i]);
            }
        }

        return buffer;
    }

    /// <summary>Reads a .dat file from a stream.</summary>
    public static PeakData Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return Parse(ms.GetBuffer().AsSpan(0, (int)ms.Length));
    }

    /// <summary>Parses a .dat file from bytes.</summary>
    public static PeakData Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < HeaderSizeV1)
        {
            throw new InvalidDataException("File too short for an audiowaveform header.");
        }

        var version = BinaryPrimitives.ReadInt32LittleEndian(bytes);
        if (version is not (1 or 2))
        {
            throw new InvalidDataException($"Unsupported .dat version {version}.");
        }

        var flags = BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]);
        var sampleRate = BinaryPrimitives.ReadInt32LittleEndian(bytes[8..]);
        var samplesPerPixel = BinaryPrimitives.ReadInt32LittleEndian(bytes[12..]);
        var length = BinaryPrimitives.ReadUInt32LittleEndian(bytes[16..]);
        var channels = 1;
        var headerSize = HeaderSizeV1;
        if (version == 2)
        {
            if (bytes.Length < HeaderSizeV2)
            {
                throw new InvalidDataException("File too short for a version 2 header.");
            }

            channels = BinaryPrimitives.ReadInt32LittleEndian(bytes[20..]);
            headerSize = HeaderSizeV2;
        }

        if (sampleRate < 1)
        {
            throw new InvalidDataException($"Invalid header: sampleRate={sampleRate}");
        }

        if (samplesPerPixel < 1)
        {
            throw new InvalidDataException($"Invalid header: samplesPerPixel={samplesPerPixel}");
        }

        if (channels < 1)
        {
            throw new InvalidDataException($"Invalid header: channels={channels}");
        }

        var is8Bit = (flags & Flag8Bit) != 0;
        var valueSize = is8Bit ? 1 : 2;
        var body = bytes[headerSize..];
        // Compare before doubling: length * channels fits in a long, length * channels * 2 may not.
        var pixelChannels = (long)length * channels;
        if (pixelChannels > body.Length / (2 * valueSize))
        {
            throw new InvalidDataException("File is truncated: fewer data bytes than the header declares.");
        }

        var valueCount = pixelChannels * 2;
        var data = new short[valueCount];
        for (var i = 0; i < data.Length; i++)
        {
            data[i] = is8Bit ? (sbyte)body[i] : BinaryPrimitives.ReadInt16LittleEndian(body[(i * 2)..]);
        }

        return new PeakData(sampleRate, samplesPerPixel, channels, is8Bit ? 8 : 16, data);
    }
}
