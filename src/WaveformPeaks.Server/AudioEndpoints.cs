using System.Globalization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace WaveformPeaks.Server;

/// <summary>Request body for registering an existing file by path.</summary>
public sealed record RegisterRequest(string? Path);

/// <summary>Public view of a job.</summary>
public sealed record JobResponse(string Id, string Status, string? Error, int? SampleRate, int? Channels, double? Duration, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    /// <summary>Maps a job.</summary>
    public static JobResponse From(AudioJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return new(job.Id, job.Status.ToString().ToLowerInvariant(), job.Error, job.SampleRate, job.Channels, job.DurationSeconds, job.CreatedAt, job.UpdatedAt);
    }

    /// <summary>Maps a job for a client, with the source and data-directory paths in <see cref="Error"/> replaced by placeholders.</summary>
    public static JobResponse From(AudioJob job, string dataDirectory)
    {
        ArgumentNullException.ThrowIfNull(job);
        var error = ErrorRedactor.Redact(job.Error, job.SourcePath, dataDirectory);
        return new(job.Id, job.Status.ToString().ToLowerInvariant(), error, job.SampleRate, job.Channels, job.DurationSeconds, job.CreatedAt, job.UpdatedAt);
    }
}

/// <summary>JSON tile in the audiowaveform JSON layout, plus the pixel offset of the slice.</summary>
public sealed record PeaksJson(int Version, int Channels, int SampleRate, int SamplesPerPixel, int Bits, int Length, int Start, short[] Data);

/// <summary>HTTP API for uploading audio and reading peaks.</summary>
public static class AudioEndpoints
{
    private static readonly string[] _audioExtensions = [".wav", ".wave", ".mp3", ".ogg", ".oga", ".opus", ".flac", ".m4a", ".aac", ".webm"];

    /// <summary>Maps the <c>/audio</c> routes.</summary>
    public static IEndpointRouteBuilder MapAudioEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/audio");
        group.MapPost("/", CreateAsync).DisableAntiforgery();
        group.MapGet("/{id}/status", StatusAsync);
        group.MapGet("/{id}/peaks.dat", DatAsync);
        group.MapGet("/{id}/peaks", PeaksAsync);
        return app;
    }

    private static async Task<IResult> CreateAsync(HttpRequest request, JobStore jobs, GenerationChannel queue, IOptions<WaveformServerOptions> options, CancellationToken ct)
    {
        var opts = options.Value;
        var id = Guid.NewGuid().ToString("N");
        string sourcePath;
        if (request.HasFormContentType)
        {
            var form = await request.ReadFormAsync(ct).ConfigureAwait(false);
            var file = form.Files.Count > 0 ? form.Files[0] : null;
            if (file is null || file.Length == 0)
            {
                return Results.Problem("Multipart request must contain a non-empty file.", statusCode: 400);
            }

            if (file.Length > opts.MaxUploadBytes)
            {
                return Results.Problem("File too large.", statusCode: 413);
            }

            var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
            if (!_audioExtensions.Contains(ext))
            {
                ext = ".wav";
            }

            var uploads = UploadsDirectory(opts);
            Directory.CreateDirectory(uploads);
            sourcePath = Path.Combine(uploads, id + ext);
            await using (var target = File.Create(sourcePath))
            {
                await file.CopyToAsync(target, ct).ConfigureAwait(false);
            }
        }
        else
        {
            RegisterRequest? body;
            try
            {
                body = await request.ReadFromJsonAsync<RegisterRequest>(ct).ConfigureAwait(false);
            }
            catch (System.Text.Json.JsonException)
            {
                return Results.Problem("Invalid JSON body.", statusCode: 400);
            }
            catch (InvalidOperationException)
            {
                return Results.Problem("Expected multipart/form-data or application/json.", statusCode: 415);
            }

            if (string.IsNullOrWhiteSpace(body?.Path))
            {
                return Results.Problem("JSON body must contain 'path'.", statusCode: 400);
            }

            sourcePath = Path.GetFullPath(body.Path);
            if (!IsUnderAllowedRoot(sourcePath, opts.AllowedPathRoots))
            {
                return Results.Problem("Path is outside the allowed roots.", statusCode: 403);
            }

            // Store the resolved target so generation reads the file that was validated here.
            sourcePath = SourcePaths.ResolveRealPath(sourcePath);
            if (!SourcePaths.IsRegularFile(sourcePath))
            {
                return Results.Problem("File not found.", statusCode: 404);
            }
        }

        var job = await jobs.CreateAsync(id, sourcePath, ct).ConfigureAwait(false);
        queue.Enqueue(id);
        return Results.Accepted($"/audio/{id}/status", JobResponse.From(job));
    }

    /// <summary>Directory under <see cref="WaveformServerOptions.DataDirectory"/> where uploaded audio is stored.</summary>
    internal static string UploadsDirectory(WaveformServerOptions options) =>
        Path.Combine(Path.GetFullPath(options.DataDirectory), "uploads");

    /// <summary>
    /// True when <paramref name="fullPath"/> lies inside one of <paramref name="roots"/> after symbolic links are resolved on
    /// both sides, so a link inside a root that points elsewhere is rejected. Matching is by whole path segment (<c>/data2</c>
    /// is not under <c>/data</c>). Comparison is case-insensitive on Windows and macOS. Returns false if a link loop is found.
    /// </summary>
    internal static bool IsUnderAllowedRoot(string fullPath, IEnumerable<string> roots)
    {
        string target;
        try
        {
            target = SourcePaths.ResolveRealPath(fullPath);
        }
        catch (IOException)
        {
            return false;
        }

        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        foreach (var root in roots)
        {
            string resolvedRoot;
            try
            {
                resolvedRoot = SourcePaths.ResolveRealPath(root);
            }
            catch (IOException)
            {
                continue;
            }

            var prefix = resolvedRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (target.StartsWith(prefix, comparison))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Returns the resolved path of <paramref name="path"/> if it is a regular file inside one of <paramref name="roots"/>,
    /// otherwise null. Used by the generation worker to re-validate a path at processing time.
    /// </summary>
    internal static string? ResolveAllowedSource(string path, IEnumerable<string> roots)
    {
        string resolved;
        try
        {
            resolved = SourcePaths.ResolveRealPath(path);
        }
        catch (IOException)
        {
            return null;
        }

        return IsUnderAllowedRoot(resolved, roots) && SourcePaths.IsRegularFile(resolved) ? resolved : null;
    }

    private static async Task<IResult> StatusAsync(string id, JobStore jobs, IOptions<WaveformServerOptions> options, CancellationToken ct)
    {
        var job = await jobs.GetAsync(id, ct).ConfigureAwait(false);
        return job is null ? Results.NotFound() : Results.Ok(JobResponse.From(job, options.Value.DataDirectory));
    }

    private static async Task<IResult> DatAsync(string id, int? zoom, HttpContext context, JobStore jobs, PeakCache cache, IOptions<WaveformServerOptions> options, CancellationToken ct)
    {
        var (peaks, job, error) = await ResolveAsync(id, jobs, cache, options, ct).ConfigureAwait(false);
        if (error is not null)
        {
            return error;
        }

        var level = peaks!.Index.SelectLevel(zoom);
        var etag = new EntityTagHeaderValue($"\"{id}-{level.SamplesPerPixel}-{level.Bits}-{peaks.Version}\"");
        SetCacheHeaders(context);
        return Results.File(PeakFile.ToBytes(level), "application/octet-stream", $"{id}.dat", lastModified: job!.UpdatedAt, entityTag: etag, enableRangeProcessing: true);
    }

    private static async Task<IResult> PeaksAsync(string id, double? start, double? end, int? zoom, string? format, int? bits, HttpContext context, JobStore jobs, PeakCache cache, IOptions<WaveformServerOptions> options, CancellationToken ct)
    {
        if (start is < 0 || end is < 0 || (start is not null && !double.IsFinite(start.Value)) || (end is not null && double.IsNaN(end.Value)) || (start is not null && end is not null && end < start))
        {
            return Results.Problem("Invalid time range.", statusCode: 400);
        }

        if (zoom is < 1)
        {
            return Results.Problem("zoom must be a positive samples-per-pixel value.", statusCode: 400);
        }

        if (bits is not (null or 8 or 16))
        {
            return Results.Problem("bits must be 8 or 16.", statusCode: 400);
        }

        var (cached, _, error) = await ResolveAsync(id, jobs, cache, options, ct).ConfigureAwait(false);
        if (error is not null)
        {
            return error;
        }

        var tile = cached!.Index.GetTile(start, end, zoom);
        var peaks = bits is { } b ? tile.Peaks.ToBits(b) : tile.Peaks;
        var binary = string.Equals(format, "binary", StringComparison.OrdinalIgnoreCase)
            || (format is null && context.Request.GetTypedHeaders().Accept.Any(a => a.MediaType == "application/octet-stream"));
        var etagText = string.Create(CultureInfo.InvariantCulture, $"\"{id}-{peaks.SamplesPerPixel}-{peaks.Bits}-{tile.StartPixel}-{peaks.Length}-{(binary ? "b" : "j")}-{cached.Version}\"");
        SetCacheHeaders(context);
        context.Response.Headers.ETag = etagText;
        context.Response.Headers.Vary = "Accept";
        if (IsNotModified(context.Request.Headers.IfNoneMatch, etagText))
        {
            return Results.StatusCode(StatusCodes.Status304NotModified);
        }

        if (binary)
        {
            context.Response.Headers["X-Peaks-Start"] = tile.StartPixel.ToString(CultureInfo.InvariantCulture);
            return Results.Bytes(PeakFile.ToBytes(peaks), "application/octet-stream");
        }

        return Results.Ok(new PeaksJson(2, peaks.Channels, peaks.SampleRate, peaks.SamplesPerPixel, peaks.Bits, peaks.Length, tile.StartPixel, peaks.Data));
    }

    private static void SetCacheHeaders(HttpContext context)
    {
        var opts = context.RequestServices.GetRequiredService<IOptions<WaveformServerOptions>>().Value;
        if (opts.CacheMaxAgeSeconds <= 0)
        {
            context.Response.Headers.CacheControl = "no-cache";
            return;
        }

        // With an API key set, responses are per-client, so shared caches must not store them.
        var scope = string.IsNullOrEmpty(opts.ApiKey) ? "public" : "private";
        context.Response.Headers.CacheControl = string.Create(CultureInfo.InvariantCulture, $"{scope}, max-age={opts.CacheMaxAgeSeconds}");
    }

    /// <summary>
    /// Evaluates If-None-Match (RFC 9110 §13.1.2) with weak comparison, as required for GET: a list is matched
    /// entry by entry, a weak (<c>W/</c>) validator matches its strong counterpart, and <c>*</c> matches any current representation.
    /// A malformed header never matches.
    /// </summary>
    internal static bool IsNotModified(StringValues ifNoneMatch, string etag)
    {
        if (!EntityTagHeaderValue.TryParseList(ifNoneMatch, out var tags))
        {
            return false;
        }

        return tags.Any(t => t.Tag.Value == "*" || string.Equals(t.Tag.Value, etag, StringComparison.Ordinal));
    }

    private static async Task<(CachedPeaks? Peaks, AudioJob? Job, IResult? Error)> ResolveAsync(string id, JobStore jobs, PeakCache cache, IOptions<WaveformServerOptions> options, CancellationToken ct)
    {
        var job = await jobs.GetAsync(id, ct).ConfigureAwait(false);
        if (job is null)
        {
            return (null, null, Results.NotFound());
        }

        if (job.Status != JobStatus.Completed)
        {
            return (null, job, Results.Conflict(JobResponse.From(job, options.Value.DataDirectory)));
        }

        var cached = await cache.GetAsync(id, ct).ConfigureAwait(false);
        return cached is null
            ? (null, job, Results.Problem("Peaks are missing from storage.", statusCode: 500))
            : (cached, job, null);
    }
}
