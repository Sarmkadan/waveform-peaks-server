using System.Text.RegularExpressions;

namespace WaveformPeaks.Server;

/// <summary>Removes server file-system paths from error text before it is returned to clients.</summary>
internal static partial class ErrorRedactor
{
    private const string PathSegmentChars = @"[^\s'""`<>()\[\]{},;]";

    /// <summary>Absolute POSIX path with at least two segments. Not matched right after <c>&lt;data&gt;</c> or a word character.</summary>
    [GeneratedRegex(@"(?<![\w<>.:/])/" + PathSegmentChars + "+/" + PathSegmentChars + "+")]
    private static partial Regex PosixPath();

    /// <summary>Drive-letter Windows path such as <c>C:\dir\file</c>.</summary>
    [GeneratedRegex(@"\b[A-Za-z]:\\[^\s'""`<>|]+")]
    private static partial Regex WindowsPath();

    /// <summary>
    /// Replaces <paramref name="sourcePath"/> with <c>&lt;source&gt;</c>, <paramref name="dataDirectory"/> with <c>&lt;data&gt;</c>
    /// and any remaining absolute POSIX or Windows path with <c>&lt;path&gt;</c>. Other text is kept. Returns null for null input.
    /// </summary>
    internal static string? Redact(string? message, string? sourcePath, string dataDirectory)
    {
        if (string.IsNullOrEmpty(message))
        {
            return message;
        }

        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var regexOptions = comparison == StringComparison.Ordinal ? RegexOptions.None : RegexOptions.IgnoreCase;

        var text = message;
        if (!string.IsNullOrEmpty(sourcePath))
        {
            text = text.Replace(sourcePath, "<source>", comparison);
        }

        var data = Path.GetFullPath(dataDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (data.Length > 0)
        {
            // The lookahead keeps a sibling such as /app/data2 from matching /app/data.
            text = Regex.Replace(text, Regex.Escape(data) + @"(?![\w.\-])", "<data>", regexOptions);
        }

        text = PosixPath().Replace(text, "<path>");
        return WindowsPath().Replace(text, "<path>");
    }
}
