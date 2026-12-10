using Microsoft.Extensions.Options;

namespace WaveformPeaks.Server;

/// <summary>
/// Background service that drains the <see cref="GenerationChannel"/> with bounded concurrency.
/// On startup it re-queues jobs left queued or running by a previous process.
/// </summary>
public sealed partial class GenerationWorker : BackgroundService
{
    private readonly GenerationChannel _queue;
    private readonly JobStore _jobs;
    private readonly IPeakStore _store;
    private readonly PeakCache _cache;
    private readonly WaveformServerOptions _options;
    private readonly string[] _sourceRoots;
    private readonly ILogger<GenerationWorker> _logger;

    /// <summary>Creates the worker.</summary>
    public GenerationWorker(
        GenerationChannel queue,
        JobStore jobs,
        IPeakStore store,
        PeakCache cache,
        IOptions<WaveformServerOptions> options,
        ILogger<GenerationWorker> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _queue = queue;
        _jobs = jobs;
        _store = store;
        _cache = cache;
        _options = options.Value;
        _sourceRoots = [.. _options.AllowedPathRoots, AudioEndpoints.UploadsDirectory(_options)];
        _logger = logger;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        foreach (var job in await _jobs.ListUnfinishedAsync(stoppingToken).ConfigureAwait(false))
        {
            _queue.Enqueue(job.Id);
        }

        using var gate = new SemaphoreSlim(Math.Max(1, _options.MaxConcurrency));
        var running = new List<Task>();
        try
        {
            await foreach (var id in _queue.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                await gate.WaitAsync(stoppingToken).ConfigureAwait(false);
                running.RemoveAll(t => t.IsCompleted);
                running.Add(Task.Run(
                    async () =>
                    {
                        try
                        {
                            await ProcessAsync(id, stoppingToken).ConfigureAwait(false);
                        }
                        finally
                        {
                            gate.Release();
                        }
                    },
                    CancellationToken.None));
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }

        await Task.WhenAll(running).ConfigureAwait(false);
    }

    /// <summary>Generates peaks for one job and records the outcome.</summary>
    internal async Task ProcessAsync(string id, CancellationToken cancellationToken)
    {
        var job = await _jobs.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (job is null || job.Status is JobStatus.Completed or JobStatus.Failed)
        {
            return;
        }

        // Re-check at processing time: the file may have been replaced by a link since the job was registered.
        var source = AudioEndpoints.ResolveAllowedSource(job.SourcePath, _sourceRoots);
        if (source is null)
        {
            LogRejected(id);
            await _jobs.MarkFailedAsync(id, "Source path is outside the allowed roots or is not a regular file.", CancellationToken.None).ConfigureAwait(false);
            return;
        }

        try
        {
            await _jobs.MarkRunningAsync(id, cancellationToken).ConfigureAwait(false);
            var pyramid = await PeakGenerator.FromFileAsync(source, _options.Generation, cancellationToken).ConfigureAwait(false);
            await _store.SaveAsync(id, pyramid, cancellationToken).ConfigureAwait(false);
            _cache.Invalidate(id);
            var duration = new TileIndex(pyramid).DurationSeconds;
            await _jobs.MarkCompletedAsync(id, pyramid.SampleRate, pyramid.Channels, duration, CancellationToken.None).ConfigureAwait(false);
            LogCompleted(id, duration);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Left in Running state; re-queued on next start.
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            LogFailed(ex, id);
            await _jobs.MarkFailedAsync(id, ex.Message, CancellationToken.None).ConfigureAwait(false);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Generated peaks for {Id} ({Duration:F1} s)")]
    private partial void LogCompleted(string id, double duration);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Peak generation failed for {Id}")]
    private partial void LogFailed(Exception ex, string id);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Rejected source for {Id}: outside the allowed roots or not a regular file")]
    private partial void LogRejected(string id);
}
