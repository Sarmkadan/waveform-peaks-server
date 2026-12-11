using Microsoft.Extensions.Options;

namespace WaveformPeaks.Server;

/// <summary>
/// Checks the <c>Waveform</c> configuration section at startup and reports every invalid key at once,
/// so bad values fail the host instead of surfacing later as job or request errors.
/// </summary>
public sealed class WaveformServerOptionsValidator : IValidateOptions<WaveformServerOptions>
{
    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, WaveformServerOptions options)
    {
        var failures = new List<string>();

        if (string.IsNullOrWhiteSpace(options.DataDirectory))
        {
            failures.Add("Waveform:DataDirectory must not be blank.");
        }

        if (!string.Equals(options.Store, "FileSystem", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(options.Store, "Memory", StringComparison.OrdinalIgnoreCase))
        {
            failures.Add($"Waveform:Store must be FileSystem or Memory (was \"{options.Store}\").");
        }

        if (options.MaxConcurrency is < 1 or > 64)
        {
            failures.Add($"Waveform:MaxConcurrency must be between 1 and 64 (was {options.MaxConcurrency}).");
        }

        if (options.MaxUploadBytes < 1)
        {
            failures.Add($"Waveform:MaxUploadBytes must be at least 1 (was {options.MaxUploadBytes}).");
        }

        var generation = options.Generation;

        if (generation.BaseSamplesPerPixel < 1)
        {
            failures.Add($"Waveform:Generation:BaseSamplesPerPixel must be at least 1 (was {generation.BaseSamplesPerPixel}).");
        }

        if (generation.Levels is < 1 or > 24)
        {
            failures.Add($"Waveform:Generation:Levels must be between 1 and 24 (was {generation.Levels}).");
        }
        else if (generation.BaseSamplesPerPixel >= 1
                 && ((long)generation.BaseSamplesPerPixel << (generation.Levels - 1)) > int.MaxValue)
        {
            failures.Add(
                $"Waveform:Generation:BaseSamplesPerPixel {generation.BaseSamplesPerPixel} with " +
                $"Waveform:Generation:Levels {generation.Levels} gives a coarsest level above {int.MaxValue} samples per pixel.");
        }

        if (generation.Bits is not (8 or 16))
        {
            failures.Add($"Waveform:Generation:Bits must be 8 or 16 (was {generation.Bits}).");
        }

        if (generation.FfmpegPath is not null && string.IsNullOrWhiteSpace(generation.FfmpegPath))
        {
            failures.Add("Waveform:Generation:FfmpegPath must be null or not blank.");
        }

        var roots = options.AllowedPathRoots ?? [];
        for (var i = 0; i < roots.Count; i++)
        {
            var root = roots[i];
            if (string.IsNullOrWhiteSpace(root))
            {
                failures.Add($"Waveform:AllowedPathRoots:{i} must not be blank.");
            }
            else if (!Path.IsPathFullyQualified(root))
            {
                failures.Add($"Waveform:AllowedPathRoots:{i} must be an absolute path (was \"{root}\").");
            }
        }

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }
}
