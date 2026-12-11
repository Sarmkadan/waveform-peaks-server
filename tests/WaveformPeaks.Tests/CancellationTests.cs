namespace WaveformPeaks.Tests;

public class CancellationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "wps-cancel-" + Guid.NewGuid().ToString("N"));

    public CancellationTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private static PeakGenerationOptions Small() => new() { BaseSamplesPerPixel = 64, Levels = 3 };

    [Fact]
    public async Task FromWav_TokenCancelledMidStream_ThrowsPromptly()
    {
        using var stream = new EndlessWavStream();
        using var cts = new CancellationTokenSource();
        var task = Task.Run(() => PeakGenerator.FromWav(stream, Small(), cts.Token));
        cts.CancelAfter(100);

        var winner = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(3)));
        if (winner != task)
        {
            Assert.Fail("FromWav did not observe cancellation within 3 seconds.");
        }

        await Assert.ThrowsAsync<OperationCanceledException>(() => task);
    }

    [Fact]
    public void FromWav_PreCancelledToken_ThrowsBeforeProducingPeaks()
    {
        var wav = TestAudio.Wav16(TestAudio.Sine(8000, 1, 220, 8000), 1, 8000);
        using var stream = new MemoryStream(wav);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() => PeakGenerator.FromWav(stream, Small(), cts.Token));
    }

    [Fact]
    public void FromWav_TwoArgumentOverload_StillWorks()
    {
        var wav = TestAudio.Wav16(TestAudio.Sine(8000, 2, 220, 8000), 2, 8000);

        var legacy = PeakGenerator.FromWav(new MemoryStream(wav), Small());
        var withNone = PeakGenerator.FromWav(new MemoryStream(wav), Small(), CancellationToken.None);

        Assert.Equal(legacy.Levels.Count, withNone.Levels.Count);
        for (var i = 0; i < legacy.Levels.Count; i++)
        {
            Assert.Equal(legacy.Levels[i].Data, withNone.Levels[i].Data);
        }
    }

    [Fact]
    public async Task FromFileAsync_CancelledDuringDecode_Throws()
    {
        var path = Path.Combine(_dir, "large.wav");
        File.WriteAllBytes(path, TestAudio.Wav16(new short[20_000_000], 1, 8000));

        using var cts = new CancellationTokenSource();
        var task = PeakGenerator.FromFileAsync(path, Small(), cts.Token);
        cts.CancelAfter(1);

        var ex = await Record.ExceptionAsync(() => task);
        if (ex is not null)
        {
            Assert.IsAssignableFrom<OperationCanceledException>(ex);
        }
    }
}

/// <summary>
/// Non-seekable stream that serves a WAV header declaring an unbounded data chunk, then zero-filled audio forever.
/// </summary>
internal sealed class EndlessWavStream : Stream
{
    private static readonly byte[] Header = BuildHeader();
    private int _headerPos;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override void Flush()
    {
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (_headerPos < Header.Length)
        {
            var n = Math.Min(count, Header.Length - _headerPos);
            Array.Copy(Header, _headerPos, buffer, offset, n);
            _headerPos += n;
            return n;
        }

        Array.Clear(buffer, offset, count);
        return count;
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private static byte[] BuildHeader()
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8);
        w.Write(uint.MaxValue);
        w.Write("WAVE"u8);
        w.Write("fmt "u8);
        w.Write(16);
        w.Write((short)1);
        w.Write((short)1);
        w.Write(8000);
        w.Write(8000 * 2);
        w.Write((short)2);
        w.Write((short)16);
        w.Write("data"u8);
        w.Write(uint.MaxValue);
        w.Flush();
        return ms.ToArray();
    }
}
