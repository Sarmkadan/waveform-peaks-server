using System.Diagnostics;

namespace WaveformPeaks.Tests;

public class WavReaderHardeningTests
{
    private static void Parse(Stream s) => WavReader.Read(s, static (_, _) => { });

    private static byte[] Build(Action<BinaryWriter> body)
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms))
        {
            body(w);
        }

        return ms.ToArray();
    }

    [Fact]
    public void Read_HugeFmtSize_ThrowsInvalidDataWithoutAllocating()
    {
        var bytes = Build(w =>
        {
            w.Write("RIFF"u8);
            w.Write(36);
            w.Write("WAVE"u8);
            w.Write("fmt "u8);
            w.Write(0xFFFFFFF0u);
            w.Write(new byte[16]);
        });

        Assert.Throws<InvalidDataException>(() => Parse(new MemoryStream(bytes)));
        Assert.Throws<InvalidDataException>(() => Parse(new TrickleStream(new MemoryStream(bytes), 7)));
    }

    [Fact]
    public void Read_TruncatedUnknownChunk_NonSeekable_ThrowsInvalidData()
    {
        var bytes = Build(w =>
        {
            w.Write("RIFF"u8);
            w.Write(0);
            w.Write("WAVE"u8);
            w.Write("LIST"u8);
            w.Write(1000);
            w.Write(new byte[10]);
        });

        Assert.Throws<InvalidDataException>(() => Parse(new TrickleStream(new MemoryStream(bytes), 7)));
        Assert.Throws<InvalidDataException>(() => Parse(new MemoryStream(bytes)));
    }

    [Fact]
    public void Read_MutatedValidWav_OnlyThrowsDocumentedExceptions()
    {
        var wav = TestAudio.Wav16(TestAudio.Sine(400, 2, 220, 8000), 2, 8000, withListChunk: true);
        var random = new Random(12345);
        var stopwatch = Stopwatch.StartNew();

        for (var i = 0; i < 3000; i++)
        {
            var variant = (byte[])wav.Clone();
            if (random.Next(2) == 0)
            {
                var edits = random.Next(1, 5);
                for (var e = 0; e < edits; e++)
                {
                    variant[random.Next(64)] = (byte)random.Next(256);
                }
            }
            else
            {
                variant = variant[..random.Next(variant.Length)];
            }

            try
            {
                Parse(new MemoryStream(variant));
            }
            catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
            {
            }

            try
            {
                Parse(new TrickleStream(new MemoryStream(variant), 5));
            }
            catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
            {
            }
        }

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"Mutation run took {stopwatch.Elapsed}.");
    }
}
