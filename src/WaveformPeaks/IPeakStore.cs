namespace WaveformPeaks;

/// <summary>Persists peak pyramids by audio id.</summary>
public interface IPeakStore
{
    /// <summary>Saves (or replaces) the pyramid for an id.</summary>
    Task SaveAsync(string id, PeakPyramid pyramid, CancellationToken cancellationToken = default);

    /// <summary>Loads the pyramid for an id, or null when none is stored.</summary>
    Task<PeakPyramid?> LoadAsync(string id, CancellationToken cancellationToken = default);

    /// <summary>Removes the pyramid for an id. Returns false when nothing was stored.</summary>
    Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default);
}

/// <summary>Validation shared by store implementations.</summary>
internal static class PeakStoreIds
{
    public static void Validate(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (id.Length > 64 || !id.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_'))
        {
            throw new ArgumentException("Id may only contain ASCII letters, digits, '-' and '_' (max 64).", nameof(id));
        }
    }
}
