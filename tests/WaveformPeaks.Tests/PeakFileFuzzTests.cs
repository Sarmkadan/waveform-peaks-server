using System.Buffers.Binary;

namespace WaveformPeaks.Tests;

public sealed class PeakFileFuzzTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "wps-fuzz-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Fact]
    public void RoundTrip_ThirtyTwoChannels()
    {
        var data = new short[3 * 64];
        for (var i = 0; i < data.Length; i++)
        {
            data[i] = (short)i;
        }

        var p = new PeakData(48000, 256, 32, 16, data);
        var parsed = PeakFile.Parse(PeakFile.ToBytes(p));

        Assert.Equal(32, parsed.Channels);
        Assert.Equal(3, parsed.Length);
        Assert.Equal(data, parsed.Data);
    }

    [Fact]
    public void RoundTrip_RandomLevels()
    {
        var rng = new Random(7);
        for (var iteration = 0; iteration < 500; iteration++)
        {
            var channels = rng.Next(1, 41);
            var bits = rng.Next(2) == 0 ? 8 : 16;
            var length = rng.Next(0, 51);
            var min = bits == 8 ? sbyte.MinValue : short.MinValue;
            var max = bits == 8 ? sbyte.MaxValue : short.MaxValue;
            var data = new short[length * channels * 2];
            for (var i = 0; i < data.Length; i++)
            {
                data[i] = (short)rng.Next(min, max + 1);
            }

            var sampleRate = rng.Next(1, 96001);
            var samplesPerPixel = rng.Next(1, 1025);
            var p = new PeakData(sampleRate, samplesPerPixel, channels, bits, data);
            var parsed = PeakFile.Parse(PeakFile.ToBytes(p));

            Assert.Equal(sampleRate, parsed.SampleRate);
            Assert.Equal(samplesPerPixel, parsed.SamplesPerPixel);
            Assert.Equal(channels, parsed.Channels);
            Assert.Equal(bits, parsed.Bits);
            Assert.Equal(data, parsed.Data);
        }
    }

    [Fact]
    public void Parse_ZeroChannels_Throws()
    {
        var bytes = PeakFile.ToBytes(new PeakData(8000, 64, 1, 16, [1, 2]));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(20), 0);

        var ex = Assert.Throws<InvalidDataException>(() => PeakFile.Parse(bytes));
        Assert.Contains("channels=0", ex.Message);
    }

    [Fact]
    public void Parse_NegativeSampleRate_Throws()
    {
        var bytes = PeakFile.ToBytes(new PeakData(8000, 64, 1, 16, [1, 2]));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), -1);

        Assert.Throws<InvalidDataException>(() => PeakFile.Parse(bytes));
    }

    [Fact]
    public void Parse_LengthLargerThanBody_ThrowsWithoutHugeAllocation()
    {
        var bytes = new byte[PeakFile.HeaderSizeV2];
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(0), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 0u);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), 8000);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), 64);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), uint.MaxValue);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(20), 1000);

        Assert.Throws<InvalidDataException>(() => PeakFile.Parse(bytes));
    }

    [Fact]
    public void Parse_TrailingBytesAfterDeclaredLength_AreIgnored()
    {
        var p = new PeakData(8000, 64, 2, 16, [-5, 5, -7, 7]);
        var bytes = PeakFile.ToBytes(p);
        var withTrailer = new byte[bytes.Length + 7];
        bytes.CopyTo(withTrailer, 0);
        Array.Fill(withTrailer, (byte)0xAB, bytes.Length, 7);

        var parsed = PeakFile.Parse(withTrailer);

        Assert.Equal(p.Data, parsed.Data);
    }

    [Fact]
    public void Parse_RandomBytes_OnlyThrowsInvalidData()
    {
        var rng = new Random(13);
        for (var i = 0; i < 5000; i++)
        {
            var buffer = new byte[rng.Next(0, 65)];
            rng.NextBytes(buffer);
            try
            {
                PeakFile.Parse(buffer);
            }
            catch (InvalidDataException)
            {
            }
        }
    }

    [Fact]
    public void Parse_ValidFileWithCorruptedHeader_OnlyThrowsInvalidData()
    {
        var rng = new Random(17);
        for (var i = 0; i < 5000; i++)
        {
            var channels = rng.Next(1, 5);
            var bits = rng.Next(2) == 0 ? 8 : 16;
            var length = rng.Next(0, 9);
            var data = new short[length * channels * 2];
            var bytes = PeakFile.ToBytes(new PeakData(rng.Next(1, 96001), rng.Next(1, 1025), channels, bits, data));

            var corruptions = rng.Next(1, 4);
            for (var c = 0; c < corruptions; c++)
            {
                bytes[rng.Next(0, PeakFile.HeaderSizeV2)] = (byte)rng.Next(256);
            }

            try
            {
                PeakFile.Parse(bytes);
            }
            catch (InvalidDataException)
            {
            }
        }
    }

    [Fact]
    public async Task FileSystemStore_ThirtyTwoChannelPyramid_RoundTrips()
    {
        var data = new short[64 * 32 * 2];
        for (var i = 0; i < data.Length; i++)
        {
            data[i] = (short)((i % 200) - 100);
        }

        var pyramid = PeakPyramid.FromBase(new PeakData(48000, 256, 32, 16, data), 3);
        var store = new FileSystemPeakStore(_dir);

        await store.SaveAsync("multitrack-32", pyramid);
        var loaded = await store.LoadAsync("multitrack-32");

        Assert.NotNull(loaded);
        Assert.Equal(pyramid.Levels.Count, loaded.Levels.Count);
        for (var i = 0; i < pyramid.Levels.Count; i++)
        {
            Assert.Equal(32, loaded.Levels[i].Channels);
            Assert.Equal(pyramid.Levels[i].SamplesPerPixel, loaded.Levels[i].SamplesPerPixel);
            Assert.Equal(pyramid.Levels[i].Data, loaded.Levels[i].Data);
        }
    }
}
