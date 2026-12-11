# waveform-peaks-server

An ASP.NET Core service and library that precomputes multi-resolution waveform peak files
(BBC audiowaveform `.dat` compatible) and serves zoom-level tiles over HTTP.

## Why

Web audio editors and podcast players need a waveform the moment a page opens. Decoding a
two-hour recording in the browser is slow and memory-hungry; computing peaks on every request
on the server is wasteful. This project computes a mipmap pyramid of min/max peaks once, stores
it as standard `.dat` files, and serves exactly the slice and resolution the client asks for.

## Features

- Streaming `PeakBuilder`: min/max per channel at a base samples-per-pixel, constant memory per chunk
- Mipmap pyramid by 2x reduction (256, 512, 1024, ... samples per pixel)
- `PeakFile`: read/write audiowaveform `.dat` v2 (8- and 16-bit), read v1
- `TileIndex`: picks the right level for a zoom value and maps a time range to pixels
- `IPeakStore` with filesystem (atomic, one `.dat` per level) and in-memory implementations
- SQLite job tracking; generation in a `BackgroundService` with bounded concurrency; unfinished jobs resume on restart
- WAV input natively (PCM 8/16/24/32-bit, float 32/64, WAVE_FORMAT_EXTENSIBLE); other formats via an optional `ffmpeg` pipe
- ETag, `Cache-Control` and HTTP Range support
- Optional API key (`X-Api-Key` header)
- Sample page using [peaks.js](https://github.com/bbc/peaks.js)

## Install

Requires the .NET 10 SDK.

```bash
git clone <this repository>
cd waveform-peaks-server
dotnet run --project src/WaveformPeaks.Server
```

Open `http://localhost:5000/` (or the URL printed on start) for the sample page.

To use only the library, reference `src/WaveformPeaks/WaveformPeaks.csproj`.

## Quick start

### HTTP

```bash
# Upload a file
curl -F file=@episode.wav http://localhost:5000/audio
# => 202 {"id":"3f2a...","status":"queued", ...}

# Or register a file already on the server (must be under Waveform:AllowedPathRoots)
curl -H 'Content-Type: application/json' -d '{"path":"/srv/audio/episode.wav"}' http://localhost:5000/audio

# Poll status
curl http://localhost:5000/audio/3f2a.../status

# Full base level as an audiowaveform .dat file (peaks.js dataUri.arraybuffer)
curl -o episode.dat http://localhost:5000/audio/3f2a.../peaks.dat
curl -o episode-2048.dat "http://localhost:5000/audio/3f2a.../peaks.dat?zoom=2048"

# A tile: seconds 60-120 at ~1024 samples per pixel, as JSON
curl "http://localhost:5000/audio/3f2a.../peaks?start=60&end=120&zoom=1024"

# The same as a binary .dat (8-bit to halve the payload)
curl -o tile.dat "http://localhost:5000/audio/3f2a.../peaks?start=60&end=120&zoom=1024&format=binary&bits=8"
```

| Route | Description |
|---|---|
| `POST /audio` | `multipart/form-data` upload, or JSON `{ "path": "..." }`. Returns 202 with the job. |
| `GET /audio/{id}/status` | Job status: `queued`, `running`, `completed`, `failed`. |
| `GET /audio/{id}/peaks.dat?zoom=` | A whole level as `.dat`. Supports ETag and Range. |
| `GET /audio/{id}/peaks?start=&end=&zoom=&format=&bits=` | A slice. JSON by default; binary with `format=binary` or `Accept: application/octet-stream`. The pixel offset of a binary slice is in `X-Peaks-Start`. |

`zoom` is a samples-per-pixel value; the coarsest stored level that does not exceed it is used.
Peak endpoints return 409 with the job body while generation is not complete.

### Library

```csharp
using WaveformPeaks;

await using var wav = File.OpenRead("episode.wav");
var pyramid = PeakGenerator.FromWav(wav, new PeakGenerationOptions { BaseSamplesPerPixel = 256, Levels = 8 });

var store = new FileSystemPeakStore("peaks");
await store.SaveAsync("episode", pyramid);

var index = new TileIndex(pyramid);
var tile = index.GetTile(startSeconds: 60, endSeconds: 120, zoom: 1024);
File.WriteAllBytes("tile.dat", PeakFile.ToBytes(tile.Peaks.ToBits(8)));
```

## Configuration

Section `Waveform` in `appsettings.json` (or environment variables such as `Waveform__ApiKey`):

| Key | Default | Meaning |
|---|---|---|
| `DataDirectory` | `data` | Uploads, peak files and the job database |
| `Store` | `FileSystem` | `FileSystem` or `Memory` |
| `ConnectionString` | `Data Source={DataDirectory}/jobs.db` | SQLite connection string |
| `MaxConcurrency` | `2` | Jobs generated in parallel |
| `MaxAttempts` | `3` | Starts allowed per job (including restarts after a crash) before it is marked failed |
| `MaxUploadBytes` | `2147483648` (2 GiB) | Largest accepted upload in bytes; larger files get `413`. Also sets the Kestrel request body limit and the multipart form limit to this value plus 1 MiB |
| `AllowedPathRoots` | `[]` | Directories allowed for path registration (empty disables it) |
| `ApiKey` | null | Required `X-Api-Key` value for `/audio` routes |
| `CacheMaxAgeSeconds` | `3600` | `max-age` for peak responses. `public` without `ApiKey`, `private` with it; `0` sends `no-cache` |
| `Generation:BaseSamplesPerPixel` | `256` | Finest level |
| `Generation:Levels` | `8` | Maximum pyramid levels |
| `Generation:Bits` | `16` | Stored bit depth, 8 or 16 |
| `Generation:FfmpegPath` | null | Path to `ffmpeg` for non-WAV input |

## Development

```bash
dotnet build
dotnet test
```

Tests are offline: they generate PCM in memory, run the API through `WebApplicationFactory`
and use in-memory SQLite.

## Roadmap

- v0.2: job deletion and re-generation endpoints, upload streaming without buffering, progress reporting
- v0.2: audiowaveform JSON import, `.dat` v1 output option
- v0.3: pluggable storage providers, per-level lazy loading for very long recordings
- Later: WebSocket/SSE job notifications, metrics

## License

MIT - see [LICENSE](LICENSE).
