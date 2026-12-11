namespace WaveformPeaks.Server;

/// <summary>Produces the peak pyramid for a source file during generation. Registered in DI so tests can replace it.</summary>
public interface IPeakSource
{
    /// <summary>Generates the peaks for the audio file at <paramref name="path"/>.</summary>
    /// <exception cref="OperationCanceledException">The token was canceled before generation finished.</exception>
    Task<PeakPyramid> GenerateAsync(string path, PeakGenerationOptions options, CancellationToken cancellationToken);
}
