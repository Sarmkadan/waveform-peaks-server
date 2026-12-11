namespace WaveformPeaks.Server;

/// <summary>Default <see cref="IPeakSource"/>: decodes the file with <see cref="PeakGenerator.FromFileAsync"/>.</summary>
public sealed class FilePeakSource : IPeakSource
{
    /// <inheritdoc />
    public Task<PeakPyramid> GenerateAsync(string path, PeakGenerationOptions options, CancellationToken cancellationToken) =>
        PeakGenerator.FromFileAsync(path, options, cancellationToken);
}
