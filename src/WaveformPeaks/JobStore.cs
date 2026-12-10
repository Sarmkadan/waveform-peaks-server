using System.Globalization;
using Microsoft.Data.Sqlite;

namespace WaveformPeaks;

/// <summary>Lifecycle state of a generation job.</summary>
public enum JobStatus
{
    /// <summary>Waiting for a worker.</summary>
    Queued,

    /// <summary>Being generated.</summary>
    Running,

    /// <summary>Peaks are available.</summary>
    Completed,

    /// <summary>Generation failed; see the error.</summary>
    Failed,
}

/// <summary>A tracked generation job.</summary>
public sealed record AudioJob(
    string Id,
    string SourcePath,
    JobStatus Status,
    string? Error,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int? SampleRate,
    int? Channels,
    double? DurationSeconds,
    int Attempts = 0);

/// <summary>
/// SQLite-backed job table. A single connection is held for the lifetime of the store and guarded by a lock,
/// which also makes <c>Data Source=:memory:</c> usable.
/// </summary>
public sealed class JobStore : IAsyncDisposable, IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly SemaphoreSlim _lock = new(1, 1);

    /// <summary>Opens the database and creates the schema if needed.</summary>
    public JobStore(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connection = new SqliteConnection(connectionString);
        _connection.Open();
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS jobs (
                id TEXT PRIMARY KEY,
                source_path TEXT NOT NULL,
                status INTEGER NOT NULL,
                error TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                sample_rate INTEGER NULL,
                channels INTEGER NULL,
                duration REAL NULL,
                attempts INTEGER NOT NULL DEFAULT 0
            );
            CREATE INDEX IF NOT EXISTS ix_jobs_status ON jobs(status);
            """;
        cmd.ExecuteNonQuery();
        AddAttemptsColumnIfMissing();
    }

    /// <summary>Creates a queued job.</summary>
    public async Task<AudioJob> CreateAsync(string id, string sourcePath, CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        await ExecuteAsync(
            "INSERT INTO jobs (id, source_path, status, created_at, updated_at) VALUES ($id, $path, $status, $now, $now)",
            cancellationToken,
            ("$id", id),
            ("$path", sourcePath),
            ("$status", (int)JobStatus.Queued),
            ("$now", Format(now))).ConfigureAwait(false);
        return new AudioJob(id, sourcePath, JobStatus.Queued, null, now, now, null, null, null, 0);
    }

    /// <summary>Gets a job by id, or null.</summary>
    public async Task<AudioJob?> GetAsync(string id, CancellationToken cancellationToken = default)
    {
        var jobs = await QueryAsync("SELECT * FROM jobs WHERE id = $id", cancellationToken, ("$id", id)).ConfigureAwait(false);
        return jobs.Count == 0 ? null : jobs[0];
    }

    /// <summary>Lists jobs that are queued or were running when the process stopped, oldest first.</summary>
    public Task<List<AudioJob>> ListUnfinishedAsync(CancellationToken cancellationToken = default) =>
        QueryAsync(
            "SELECT * FROM jobs WHERE status IN ($q, $r) ORDER BY created_at",
            cancellationToken,
            ("$q", (int)JobStatus.Queued),
            ("$r", (int)JobStatus.Running));

    /// <summary>Marks a job as running and counts this start in <see cref="AudioJob.Attempts"/>.</summary>
    public Task MarkRunningAsync(string id, CancellationToken cancellationToken = default) =>
        ExecuteAsync(
            "UPDATE jobs SET status = $s, error = NULL, attempts = attempts + 1, updated_at = $now WHERE id = $id",
            cancellationToken,
            ("$s", (int)JobStatus.Running),
            ("$now", Format(DateTimeOffset.UtcNow)),
            ("$id", id));

    /// <summary>Marks a job as failed with an error message.</summary>
    public Task MarkFailedAsync(string id, string error, CancellationToken cancellationToken = default) =>
        SetStatusAsync(id, JobStatus.Failed, error, cancellationToken);

    /// <summary>Marks a job as completed and records audio metadata.</summary>
    public Task MarkCompletedAsync(string id, int sampleRate, int channels, double durationSeconds, CancellationToken cancellationToken = default) =>
        ExecuteAsync(
            "UPDATE jobs SET status = $s, error = NULL, updated_at = $now, sample_rate = $sr, channels = $ch, duration = $d WHERE id = $id",
            cancellationToken,
            ("$s", (int)JobStatus.Completed),
            ("$now", Format(DateTimeOffset.UtcNow)),
            ("$sr", sampleRate),
            ("$ch", channels),
            ("$d", durationSeconds),
            ("$id", id));

    /// <inheritdoc />
    public void Dispose()
    {
        _connection.Dispose();
        _lock.Dispose();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _connection.DisposeAsync().ConfigureAwait(false);
        _lock.Dispose();
    }

    private Task SetStatusAsync(string id, JobStatus status, string? error, CancellationToken cancellationToken) =>
        ExecuteAsync(
            "UPDATE jobs SET status = $s, error = $e, updated_at = $now WHERE id = $id",
            cancellationToken,
            ("$s", (int)status),
            ("$e", error),
            ("$now", Format(DateTimeOffset.UtcNow)),
            ("$id", id));

    private static string Format(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);

    // Databases created before the attempts column existed keep their schema, so add it in place.
    private void AddAttemptsColumnIfMissing()
    {
        using var check = _connection.CreateCommand();
        check.CommandText = "SELECT COUNT(*) FROM pragma_table_info('jobs') WHERE name = 'attempts'";
        if (Convert.ToInt64(check.ExecuteScalar(), CultureInfo.InvariantCulture) > 0)
        {
            return;
        }

        using var alter = _connection.CreateCommand();
        alter.CommandText = "ALTER TABLE jobs ADD COLUMN attempts INTEGER NOT NULL DEFAULT 0";
        alter.ExecuteNonQuery();
    }

    private async Task ExecuteAsync(string sql, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var cmd = Build(sql, parameters);
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<List<AudioJob>> QueryAsync(string sql, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var cmd = Build(sql, parameters);
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var result = new List<AudioJob>();
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                result.Add(new AudioJob(
                    reader.GetString(reader.GetOrdinal("id")),
                    reader.GetString(reader.GetOrdinal("source_path")),
                    (JobStatus)reader.GetInt32(reader.GetOrdinal("status")),
                    GetNullable(reader, "error", r => r.GetString(r.GetOrdinal("error"))),
                    DateTimeOffset.Parse(reader.GetString(reader.GetOrdinal("created_at")), CultureInfo.InvariantCulture),
                    DateTimeOffset.Parse(reader.GetString(reader.GetOrdinal("updated_at")), CultureInfo.InvariantCulture),
                    GetNullable<int?>(reader, "sample_rate", r => r.GetInt32(r.GetOrdinal("sample_rate"))),
                    GetNullable<int?>(reader, "channels", r => r.GetInt32(r.GetOrdinal("channels"))),
                    GetNullable<double?>(reader, "duration", r => r.GetDouble(r.GetOrdinal("duration"))),
                    reader.GetInt32(reader.GetOrdinal("attempts"))));
            }

            return result;
        }
        finally
        {
            _lock.Release();
        }
    }

    private static T? GetNullable<T>(SqliteDataReader reader, string column, Func<SqliteDataReader, T> get) =>
        reader.IsDBNull(reader.GetOrdinal(column)) ? default : get(reader);

    private SqliteCommand Build(string sql, (string Name, object? Value)[] parameters)
    {
        var cmd = _connection.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return cmd;
    }
}
