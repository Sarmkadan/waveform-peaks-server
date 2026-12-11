namespace WaveformPeaks;

/// <summary>
/// Fast lookup over a <see cref="PeakPyramid"/>: picks the right level for a zoom value and
/// maps a time range to a pixel range on that level.
/// </summary>
public sealed class TileIndex
{
    private readonly int[] _levelSpp;

    /// <summary>Creates an index over a pyramid.</summary>
    public TileIndex(PeakPyramid pyramid)
    {
        ArgumentNullException.ThrowIfNull(pyramid);
        Pyramid = pyramid;
        _levelSpp = pyramid.Levels.Select(l => l.SamplesPerPixel).ToArray();
    }

    /// <summary>Gets the indexed pyramid.</summary>
    public PeakPyramid Pyramid { get; }

    /// <summary>
    /// Gets the duration of the audio in seconds. Exact when the pyramid records its frame count; otherwise an upper bound,
    /// because the base level's last pixel is partial and the estimate rounds up to a whole pixel.
    /// </summary>
    public double DurationSeconds => Pyramid.TotalFrames is { } frames
        ? (double)frames / Pyramid.SampleRate
        : (double)Pyramid.Base.Length * Pyramid.Base.SamplesPerPixel / Pyramid.SampleRate;

    /// <summary>
    /// Returns the coarsest level whose samples-per-pixel is less than or equal to <paramref name="zoom"/>.
    /// A null or too-small zoom returns the base level.
    /// </summary>
    public PeakData SelectLevel(int? zoom)
    {
        if (zoom is null)
        {
            return Pyramid.Base;
        }

        var idx = Array.BinarySearch(_levelSpp, zoom.Value);
        if (idx < 0)
        {
            idx = Math.Max(0, ~idx - 1);
        }

        return Pyramid.Levels[idx];
    }

    /// <summary>
    /// Maps a time range in seconds to a clamped pixel range on a level. Missing bounds mean start/end of audio;
    /// a <c>+Infinity</c> end also means end of audio. Finite values outside the audio are clamped.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="startSeconds"/> is NaN or infinite, or <paramref name="endSeconds"/> is NaN or <c>-Infinity</c>.
    /// </exception>
    public static (int Start, int Count) PixelRange(PeakData level, double? startSeconds, double? endSeconds)
    {
        ArgumentNullException.ThrowIfNull(level);
        if (startSeconds is { } s0 && !double.IsFinite(s0))
        {
            throw new ArgumentOutOfRangeException(nameof(startSeconds), startSeconds, "Start must be a finite number of seconds.");
        }

        if (endSeconds is { } e0 && (double.IsNaN(e0) || double.IsNegativeInfinity(e0)))
        {
            throw new ArgumentOutOfRangeException(nameof(endSeconds), endSeconds, "End must be a number of seconds or +Infinity.");
        }

        var pixelsPerSecond = (double)level.SampleRate / level.SamplesPerPixel;
        var start = startSeconds is { } s ? (long)Math.Clamp(Math.Floor(Math.Max(0, s) * pixelsPerSecond), 0, level.Length) : 0;
        var end = endSeconds is { } e && !double.IsPositiveInfinity(e)
            ? (long)Math.Clamp(Math.Ceiling(Math.Max(0, e) * pixelsPerSecond), 0, level.Length)
            : level.Length;
        start = Math.Clamp(start, 0, level.Length);
        end = Math.Clamp(end, start, level.Length);
        return ((int)start, (int)(end - start));
    }

    /// <summary>Selects a level and slices the requested time range out of it.</summary>
    public PeakTile GetTile(double? startSeconds, double? endSeconds, int? zoom)
    {
        var level = SelectLevel(zoom);
        var (start, count) = PixelRange(level, startSeconds, endSeconds);
        return new PeakTile(start, level.Slice(start, count));
    }
}

/// <summary>A slice of one pyramid level, with the pixel offset it starts at.</summary>
public sealed record PeakTile(int StartPixel, PeakData Peaks);
