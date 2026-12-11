using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Options;

namespace WaveformPeaks.Server;

/// <summary>
/// Raises the Kestrel request body limit and the multipart form limit to <see cref="WaveformServerOptions.MaxUploadBytes"/>
/// plus 1 MiB of multipart overhead, so the framework defaults (about 28.6 MiB and 128 MiB) do not cut off uploads
/// that the endpoint itself accepts.
/// </summary>
internal sealed class UploadLimits(IOptions<WaveformServerOptions> options) : IPostConfigureOptions<KestrelServerOptions>, IPostConfigureOptions<FormOptions>
{
    private const long MultipartOverheadBytes = 1024 * 1024;

    /// <inheritdoc/>
    public void PostConfigure(string? name, KestrelServerOptions serverOptions)
    {
        ArgumentNullException.ThrowIfNull(serverOptions);
        serverOptions.Limits.MaxRequestBodySize = options.Value.MaxUploadBytes + MultipartOverheadBytes;
    }

    /// <inheritdoc/>
    public void PostConfigure(string? name, FormOptions formOptions)
    {
        ArgumentNullException.ThrowIfNull(formOptions);
        formOptions.MultipartBodyLengthLimit = options.Value.MaxUploadBytes + MultipartOverheadBytes;
    }
}
