using System.Diagnostics;

namespace WaveformPeaks;

/// <summary>Settings for peak generation.</summary>
public sealed class PeakGenerationOptions
{
    /// <summary>Gets or sets the samples-per-pixel of the finest level. Default 256.</summary>
    public int BaseSamplesPerPixel { get; set; } = 256;

    /// <summary>Gets or sets the maximum number of pyramid levels. Default 8.</summary>
    public int Levels { get; set; } = 8;

    /// <summary>Gets or sets the output bit depth, 8 or 16. Default 16.</summary>
    public int Bits { get; set; } = 16;

    /// <summary>
    /// Gets or sets the ffmpeg executable used for non-WAV input. Null disables non-WAV input.
    /// </summary>
    public string? FfmpegPath { get; set; }
}

/// <summary>
/// Decodes an audio file (WAV natively, anything else through an ffmpeg pipe) and builds a peak pyramid.
/// </summary>
public static class PeakGenerator
{
    /// <summary>Generates peaks from a stream containing WAV data.</summary>
    public static PeakPyramid FromWav(Stream wav, PeakGenerationOptions options) =>
        FromWav(wav, options, CancellationToken.None);

    /// <summary>
    /// Generates peaks from a stream containing WAV data. Cancellation is checked before each decoded chunk,
    /// so decoding stops within one chunk of the token firing.
    /// </summary>
    /// <exception cref="OperationCanceledException">The token was cancelled before decoding finished.</exception>
    public static PeakPyramid FromWav(Stream wav, PeakGenerationOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        PeakBuilder? builder = null;
        WavReader.Read(wav, (format, samples) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            builder ??= new PeakBuilder(format.SampleRate, format.Channels, options.BaseSamplesPerPixel);
            builder.AddSamples(samples);
        });
        if (builder is null)
        {
            throw new InvalidDataException("The audio contains no samples.");
        }

        var pyramid = builder.BuildPyramid(options.Levels);
        return options.Bits == 16 ? pyramid : new PeakPyramid(pyramid.Levels.Select(l => l.ToBits(options.Bits)));
    }

    /// <summary>Generates peaks from a file on disk.</summary>
    public static async Task<PeakPyramid> FromFileAsync(string path, PeakGenerationOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(options);
        if (IsWav(path))
        {
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
            return await Task.Run(() => FromWav(file, options, cancellationToken), cancellationToken).ConfigureAwait(false);
        }

        if (string.IsNullOrWhiteSpace(options.FfmpegPath))
        {
            throw new NotSupportedException($"Only WAV input is supported without ffmpeg (got '{Path.GetExtension(path)}').");
        }

        return await FromFfmpegAsync(options.FfmpegPath, path, options, cancellationToken).ConfigureAwait(false);
    }

    private static bool IsWav(string path)
    {
        Span<byte> magic = stackalloc byte[12];
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (fs.ReadAtLeast(magic, magic.Length, throwOnEndOfStream: false) < magic.Length)
        {
            return false;
        }

        var riff = magic[..4];
        return (riff.SequenceEqual("RIFF"u8) || riff.SequenceEqual("RF64"u8) || riff.SequenceEqual("BW64"u8))
            && magic[8..].SequenceEqual("WAVE"u8);
    }

    private static async Task<PeakPyramid> FromFfmpegAsync(string ffmpeg, string path, PeakGenerationOptions options, CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo(ffmpeg)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in new[] { "-nostdin", "-v", "error", "-i", path, "-vn", "-f", "wav", "-acodec", "pcm_s16le", "-" })
        {
            psi.ArgumentList.Add(arg);
        }

        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start ffmpeg.");
        await using var registration = cancellationToken.Register(() =>
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // Process already exited.
            }
        });
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        PeakPyramid? pyramid = null;
        Exception? decodeError = null;
        try
        {
            pyramid = await Task.Run(() => FromWav(process.StandardOutput.BaseStream, options), cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidDataException ex)
        {
            decodeError = ex;
        }

        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        if (process.ExitCode != 0 || pyramid is null)
        {
            throw new InvalidOperationException($"ffmpeg failed (exit {process.ExitCode}): {stderr.Trim()}", decodeError);
        }

        return pyramid;
    }
}
