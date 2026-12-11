using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Options;
using WaveformPeaks;
using WaveformPeaks.Server;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOptions<WaveformServerOptions>().Bind(builder.Configuration.GetSection("Waveform")).ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<WaveformServerOptions>, WaveformServerOptionsValidator>();
builder.Services.AddSingleton<IPostConfigureOptions<KestrelServerOptions>, UploadLimits>();
builder.Services.AddSingleton<IPostConfigureOptions<FormOptions>, UploadLimits>();
builder.Services.AddMemoryCache(o => o.SizeLimit = 256L * 1024 * 1024);
builder.Services.AddSingleton<IPeakStore>(sp =>
{
    var opts = sp.GetRequiredService<IOptions<WaveformServerOptions>>().Value;
    return string.Equals(opts.Store, "Memory", StringComparison.OrdinalIgnoreCase)
        ? new InMemoryPeakStore()
        : new FileSystemPeakStore(Path.Combine(opts.DataDirectory, "peaks"));
});
builder.Services.AddSingleton(sp =>
{
    var opts = sp.GetRequiredService<IOptions<WaveformServerOptions>>().Value;
    Directory.CreateDirectory(opts.DataDirectory);
    return new JobStore(opts.ConnectionString ?? $"Data Source={Path.Combine(opts.DataDirectory, "jobs.db")}");
});
builder.Services.AddSingleton<GenerationChannel>();
builder.Services.AddSingleton<PeakCache>();
builder.Services.AddSingleton<IPeakSource, FilePeakSource>();
builder.Services.AddHostedService<GenerationWorker>();

var app = builder.Build();

app.UseMiddleware<ApiKeyMiddleware>();
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapAudioEndpoints();
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.Run();

/// <summary>Entry point, exposed for integration tests.</summary>
public partial class Program;
