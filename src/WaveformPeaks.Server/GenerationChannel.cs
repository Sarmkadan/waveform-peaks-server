using System.Threading.Channels;

namespace WaveformPeaks.Server;

/// <summary>Unbounded in-process queue of job ids awaiting generation.</summary>
public sealed class GenerationChannel
{
    private readonly Channel<string> _channel = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });

    /// <summary>Enqueues a job id.</summary>
    public void Enqueue(string id)
    {
        if (!_channel.Writer.TryWrite(id))
        {
            throw new InvalidOperationException("Generation queue is closed.");
        }
    }

    /// <summary>Gets the reader side.</summary>
    public ChannelReader<string> Reader => _channel.Reader;
}
