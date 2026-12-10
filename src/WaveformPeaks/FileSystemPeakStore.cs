using System.Globalization;

namespace WaveformPeaks;

/// <summary>
/// Stores each pyramid level as a standard audiowaveform .dat file: <c>{root}/{id}/{samplesPerPixel}.dat</c>.
/// Writes go to a temporary directory first and are swapped in, so readers never see a half-written pyramid.
/// </summary>
public sealed class FileSystemPeakStore : IPeakStore
{
    private readonly string _root;

    /// <summary>Creates a store rooted at a directory (created if missing).</summary>
    public FileSystemPeakStore(string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        _root = Path.GetFullPath(rootDirectory);
        Directory.CreateDirectory(_root);
    }

    /// <summary>Gets the path of the .dat file for a level, whether or not it exists.</summary>
    public string GetLevelPath(string id, int samplesPerPixel)
    {
        PeakStoreIds.Validate(id);
        return Path.Combine(_root, id, samplesPerPixel.ToString(CultureInfo.InvariantCulture) + ".dat");
    }

    /// <inheritdoc />
    public async Task SaveAsync(string id, PeakPyramid pyramid, CancellationToken cancellationToken = default)
    {
        PeakStoreIds.Validate(id);
        ArgumentNullException.ThrowIfNull(pyramid);
        var target = Path.Combine(_root, id);
        var staging = Path.Combine(_root, "." + id + "." + Guid.NewGuid().ToString("N") + ".tmp");
        Directory.CreateDirectory(staging);
        foreach (var level in pyramid.Levels)
        {
            var file = Path.Combine(staging, level.SamplesPerPixel.ToString(CultureInfo.InvariantCulture) + ".dat");
            await File.WriteAllBytesAsync(file, PeakFile.ToBytes(level), cancellationToken).ConfigureAwait(false);
        }

        if (Directory.Exists(target))
        {
            var old = target + "." + Guid.NewGuid().ToString("N") + ".old";
            Directory.Move(target, old);
            Directory.Move(staging, target);
            Directory.Delete(old, recursive: true);
        }
        else
        {
            Directory.Move(staging, target);
        }
    }

    /// <inheritdoc />
    public async Task<PeakPyramid?> LoadAsync(string id, CancellationToken cancellationToken = default)
    {
        PeakStoreIds.Validate(id);
        var dir = Path.Combine(_root, id);
        if (!Directory.Exists(dir))
        {
            return null;
        }

        var levels = new List<PeakData>();
        foreach (var file in Directory.EnumerateFiles(dir, "*.dat"))
        {
            var bytes = await File.ReadAllBytesAsync(file, cancellationToken).ConfigureAwait(false);
            levels.Add(PeakFile.Parse(bytes));
        }

        return levels.Count == 0 ? null : new PeakPyramid(levels);
    }

    /// <inheritdoc />
    public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default)
    {
        PeakStoreIds.Validate(id);
        var dir = Path.Combine(_root, id);
        if (!Directory.Exists(dir))
        {
            return Task.FromResult(false);
        }

        Directory.Delete(dir, recursive: true);
        return Task.FromResult(true);
    }
}
