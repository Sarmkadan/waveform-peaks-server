using WaveformPeaks.Server;

namespace WaveformPeaks.Tests;

public sealed class GenerationChannelTests
{
    [Fact]
    public async Task Enqueue_SameIdTwice_SecondIsRejectedAndOnlyOneIsReadable()
    {
        var channel = new GenerationChannel();

        Assert.True(channel.Enqueue("a"));
        Assert.False(channel.Enqueue("a"));

        Assert.Equal(["a"], await TakeAsync(channel, 1));
        Assert.False(channel.Reader.TryRead(out _));
    }

    [Fact]
    public async Task Enqueue_AfterIdWasRead_CanBeEnqueuedAgain()
    {
        var channel = new GenerationChannel();

        Assert.True(channel.Enqueue("a"));
        Assert.Equal(["a"], await TakeAsync(channel, 1));

        Assert.True(channel.Enqueue("a"));
        Assert.Equal(["a"], await TakeAsync(channel, 1));
    }

    [Fact]
    public async Task ReadAllAsync_DistinctIds_YieldedInFifoOrder()
    {
        var channel = new GenerationChannel();

        Assert.True(channel.Enqueue("b"));
        Assert.True(channel.Enqueue("a"));
        Assert.False(channel.Enqueue("a"));
        Assert.True(channel.Enqueue("c"));

        Assert.Equal(["b", "a", "c"], await TakeAsync(channel, 3));
    }

    [Fact]
    public async Task Enqueue_FromParallelTasksWithSameId_AddsExactlyOneItem()
    {
        var channel = new GenerationChannel();
        using var start = new ManualResetEventSlim(initialState: false);

        var tasks = Enumerable.Range(0, 8)
            .Select(_ => Task.Run(() =>
            {
                start.Wait();
                return channel.Enqueue("x");
            }))
            .ToArray();
        start.Set();
        var results = await Task.WhenAll(tasks);

        Assert.Equal(1, results.Count(added => added));
        Assert.Equal(["x"], await TakeAsync(channel, 1));
        Assert.False(channel.Reader.TryRead(out _));
    }

    private static async Task<List<string>> TakeAsync(GenerationChannel channel, int count)
    {
        var taken = new List<string>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await foreach (var id in channel.ReadAllAsync(cts.Token))
        {
            taken.Add(id);
            if (taken.Count == count)
            {
                break;
            }
        }

        return taken;
    }
}
