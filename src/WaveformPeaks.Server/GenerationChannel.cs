using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace WaveformPeaks.Server;

/// <summary>Unbounded in-process queue of job ids awaiting generation.</summary>
public sealed class GenerationChannel
{
    private readonly Channel<string> _channel = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });

    // Ids that are in the channel and have not yet been read through ReadAllAsync.
    private readonly ConcurrentDictionary<string, byte> _pending = new(StringComparer.Ordinal);

    /// <summary>Enqueues a job id unless it is already waiting in the queue.</summary>
    /// <returns><c>true</c> if the id was added; <c>false</c> if it was already pending, in which case nothing is written.</returns>
    /// <exception cref="InvalidOperationException">The queue is closed.</exception>
    public bool Enqueue(string id)
    {
        if (!_pending.TryAdd(id, 0))
        {
            return false;
        }

        if (!_channel.Writer.TryWrite(id))
        {
            _pending.TryRemove(id, out _);
            throw new InvalidOperationException("Generation queue is closed.");
        }

        return true;
    }

    /// <summary>Gets the reader side.</summary>
    /// <remarks>Ids read directly from this reader are not removed from the pending set, so they cannot be re-enqueued until <see cref="ReadAllAsync"/> is used for reading.</remarks>
    public ChannelReader<string> Reader => _channel.Reader;

    /// <summary>Yields queued job ids in FIFO order until the queue is completed or <paramref name="cancellationToken"/> is canceled.</summary>
    /// <remarks>Each id stops being pending when it is yielded, so it may be enqueued again afterwards.</remarks>
    public async IAsyncEnumerable<string> ReadAllAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var id in _channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            _pending.TryRemove(id, out _);
            yield return id;
        }
    }
}
