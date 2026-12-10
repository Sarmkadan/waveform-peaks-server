using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace WaveformPeaks.Server;

/// <summary>
/// Optional API key gate for <c>/audio</c> routes. When <see cref="WaveformServerOptions.ApiKey"/> is set,
/// requests must send it in <c>X-Api-Key</c> (or the <c>api_key</c> query parameter, for media elements).
/// </summary>
public sealed class ApiKeyMiddleware
{
    private readonly RequestDelegate _next;
    private readonly byte[]? _key;

    /// <summary>Creates the middleware.</summary>
    public ApiKeyMiddleware(RequestDelegate next, IOptions<WaveformServerOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _next = next;
        _key = string.IsNullOrEmpty(options.Value.ApiKey) ? null : Encoding.UTF8.GetBytes(options.Value.ApiKey);
    }

    /// <summary>Processes a request.</summary>
    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (_key is null || !context.Request.Path.StartsWithSegments("/audio", StringComparison.OrdinalIgnoreCase))
        {
            return _next(context);
        }

        var supplied = context.Request.Headers["X-Api-Key"].ToString();
        if (string.IsNullOrEmpty(supplied))
        {
            supplied = context.Request.Query["api_key"].ToString();
        }

        if (CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(supplied), _key))
        {
            return _next(context);
        }

        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return Task.CompletedTask;
    }
}
