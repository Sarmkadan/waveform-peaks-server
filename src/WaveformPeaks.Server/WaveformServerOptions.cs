namespace WaveformPeaks.Server;

/// <summary>Configuration bound from the <c>Waveform</c> section.</summary>
public sealed class WaveformServerOptions
{
    /// <summary>Gets or sets the directory for uploads and (when the file store is used) peak files.</summary>
    public string DataDirectory { get; set; } = "data";

    /// <summary>Gets or sets the store kind: <c>FileSystem</c> (default) or <c>Memory</c>.</summary>
    public string Store { get; set; } = "FileSystem";

    /// <summary>Gets or sets the SQLite connection string for job tracking. Defaults to a file under the data directory.</summary>
    public string? ConnectionString { get; set; }

    /// <summary>Gets or sets the maximum number of jobs generated at the same time.</summary>
    public int MaxConcurrency { get; set; } = 2;

    /// <summary>
    /// Gets or sets how many times a job may be started (including restarts after a crash) before it is marked failed.
    /// Default 3. Values below 1 are treated as 1.
    /// </summary>
    public int MaxAttempts { get; set; } = 3;

    /// <summary>Gets or sets the maximum upload size in bytes. Default 2 GiB.</summary>
    public long MaxUploadBytes { get; set; } = 2L * 1024 * 1024 * 1024;

    /// <summary>
    /// Gets or sets the directories from which existing files may be registered by path.
    /// Empty means path registration is disabled.
    /// </summary>
    public IList<string> AllowedPathRoots { get; set; } = [];

    /// <summary>Gets or sets the API key required in the <c>X-Api-Key</c> header. Null disables the check.</summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// Gets or sets the <c>max-age</c> in seconds for peak responses. Default 3600. Zero or a negative value sends
    /// <c>no-cache</c> instead.
    /// </summary>
    public int CacheMaxAgeSeconds { get; set; } = 3600;

    /// <summary>Gets or sets peak generation settings.</summary>
    public PeakGenerationOptions Generation { get; set; } = new();
}
