using System.Runtime.InteropServices;
using System.Text;

namespace WaveformPeaks.Server;

/// <summary>Resolves symbolic links and classifies filesystem entries for paths supplied by clients.</summary>
internal static class SourcePaths
{
    private const int MaxSymbolicLinks = 40;
    private const int StModeFileTypeMask = 0xF000;
    private const int StModeRegularFile = 0x8000;
    private const int StatBufferSize = 256;

    /// <summary>
    /// Returns the absolute path with every symbolic link replaced by its target, including links used as directory
    /// components. Components that do not exist are kept as written, so the result is also usable for missing files.
    /// </summary>
    /// <exception cref="IOException">More than 40 symbolic links were followed, which indicates a loop.</exception>
    internal static string ResolveRealPath(string path)
    {
        var absolute = Path.GetFullPath(path);
        var current = Path.GetPathRoot(absolute)!;
        var pending = new Stack<string>(SplitSegments(absolute).Reverse());
        var links = 0;
        while (pending.Count > 0)
        {
            var segment = pending.Pop();
            if (segment == ".")
            {
                continue;
            }

            if (segment == "..")
            {
                // `current` is already fully resolved, so its parent is the real parent.
                current = Path.GetDirectoryName(current) ?? current;
                continue;
            }

            var next = Path.Combine(current, segment);
            var target = new FileInfo(next).LinkTarget;
            if (target is null)
            {
                current = next;
                continue;
            }

            if (++links > MaxSymbolicLinks)
            {
                throw new IOException("Too many symbolic links in path.");
            }

            // A relative target is interpreted in the directory that holds the link (`current`); an absolute one restarts at its root.
            if (Path.IsPathRooted(target))
            {
                current = Path.GetPathRoot(target)!;
            }

            foreach (var part in SplitSegments(target).Reverse())
            {
                pending.Push(part);
            }
        }

        return current;
    }

    /// <summary>
    /// True when <paramref name="path"/> names an existing regular file. Directories, devices, FIFOs and sockets return false.
    /// On Linux x64 and arm64 the type is read from <c>st_mode</c> with <c>stat</c>, which never opens the file, so a FIFO cannot
    /// block the caller. Elsewhere, or if <c>stat</c> is unavailable, only existence and not-a-directory are checked.
    /// </summary>
    internal static bool IsRegularFile(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        var modeOffset = StModeOffset();
        if (modeOffset < 0)
        {
            return true;
        }

        var buffer = Marshal.AllocHGlobal(StatBufferSize);
        try
        {
            if (Stat(Encoding.UTF8.GetBytes(path + "\0"), buffer) != 0)
            {
                return false;
            }

            return (Marshal.ReadInt32(buffer, modeOffset) & StModeFileTypeMask) == StModeRegularFile;
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            // Older glibc exports only __xstat; fall back to the existence check rather than rejecting every file.
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    // Offset of st_mode in glibc's struct stat, which differs between the two architectures.
    private static int StModeOffset() => OperatingSystem.IsLinux()
        ? RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => 24,
            Architecture.Arm64 => 16,
            _ => -1,
        }
        : -1;

    private static string[] SplitSegments(string path) =>
        path[(Path.GetPathRoot(path)?.Length ?? 0)..]
            .Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);

    [DllImport("libc", EntryPoint = "stat", SetLastError = true)]
    private static extern int Stat(byte[] utf8NulTerminatedPath, IntPtr buffer);
}
