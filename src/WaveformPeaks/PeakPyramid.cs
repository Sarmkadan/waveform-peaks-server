namespace WaveformPeaks;

/// <summary>
/// A mipmap pyramid of peak levels, ordered from finest (smallest samples-per-pixel) to coarsest.
/// </summary>
public sealed class PeakPyramid
{
    /// <summary>
    /// Creates a pyramid from levels. Levels are sorted by samples-per-pixel and must agree on rate and channels.
    /// </summary>
    public PeakPyramid(IEnumerable<PeakData> levels) : this(levels, null)
    {
    }

    /// <summary>
    /// Creates a pyramid from levels that were built from <paramref name="totalFrames"/> audio frames. The count is exact,
    /// unlike the duration implied by the base level, which is rounded up to a whole pixel.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="totalFrames"/> is negative.</exception>
    public PeakPyramid(IEnumerable<PeakData> levels, long totalFrames) : this(levels, (long?)ValidateFrames(totalFrames))
    {
    }

    private PeakPyramid(IEnumerable<PeakData> levels, long? totalFrames)
    {
        ArgumentNullException.ThrowIfNull(levels);
        var sorted = levels.OrderBy(l => l.SamplesPerPixel).ToArray();
        if (sorted.Length == 0)
        {
            throw new ArgumentException("A pyramid needs at least one level.", nameof(levels));
        }

        var first = sorted[0];
        for (var i = 1; i < sorted.Length; i++)
        {
            if (sorted[i].SampleRate != first.SampleRate || sorted[i].Channels != first.Channels)
            {
                throw new ArgumentException("All levels must share sample rate and channel count.", nameof(levels));
            }

            if (sorted[i].SamplesPerPixel == sorted[i - 1].SamplesPerPixel)
            {
                throw new ArgumentException("Duplicate samples-per-pixel level.", nameof(levels));
            }
        }

        Levels = sorted;
        TotalFrames = totalFrames;
    }

    /// <summary>Gets the levels, finest first.</summary>
    public IReadOnlyList<PeakData> Levels { get; }

    /// <summary>
    /// Gets the exact number of frames the pyramid was built from, or null when unknown (for example after loading
    /// from a store, which does not persist it). Never negative.
    /// </summary>
    public long? TotalFrames { get; }

    /// <summary>Gets the finest level.</summary>
    public PeakData Base => Levels[0];

    /// <summary>Gets the sample rate.</summary>
    public int SampleRate => Base.SampleRate;

    /// <summary>Gets the channel count.</summary>
    public int Channels => Base.Channels;

    /// <summary>
    /// Builds a pyramid from a base level by repeated 2x reduction. Reduction stops early when a level shrinks to one pixel.
    /// </summary>
    public static PeakPyramid FromBase(PeakData baseLevel, int levelCount) => Reduce(baseLevel, levelCount, null);

    /// <summary>
    /// Builds a pyramid as <see cref="FromBase(PeakData, int)"/> does, and records <paramref name="totalFrames"/> as its exact frame count.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="totalFrames"/> is negative.</exception>
    public static PeakPyramid FromBase(PeakData baseLevel, int levelCount, long totalFrames) =>
        Reduce(baseLevel, levelCount, ValidateFrames(totalFrames));

    private static PeakPyramid Reduce(PeakData baseLevel, int levelCount, long? totalFrames)
    {
        ArgumentNullException.ThrowIfNull(baseLevel);
        ArgumentOutOfRangeException.ThrowIfLessThan(levelCount, 1);
        var levels = new List<PeakData>(levelCount) { baseLevel };
        while (levels.Count < levelCount && levels[^1].Length > 1)
        {
            levels.Add(levels[^1].Reduce2X());
        }

        return new PeakPyramid(levels, totalFrames);
    }

    private static long ValidateFrames(long totalFrames)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(totalFrames);
        return totalFrames;
    }
}
