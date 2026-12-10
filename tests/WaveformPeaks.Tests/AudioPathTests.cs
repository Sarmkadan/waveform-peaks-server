using System.Diagnostics;
using WaveformPeaks.Server;

namespace WaveformPeaks.Tests;

public sealed class AudioPathTests : IDisposable
{
    private readonly string _base = Path.Combine(Path.GetTempPath(), "wps-paths-" + Guid.NewGuid().ToString("N"));
    private readonly string _data;
    private readonly string _data2;

    public AudioPathTests()
    {
        _data = Path.Combine(_base, "data");
        _data2 = Path.Combine(_base, "data2");
        Directory.CreateDirectory(_data);
        Directory.CreateDirectory(_data2);
    }

    public void Dispose()
    {
        if (Directory.Exists(_base))
        {
            Directory.Delete(_base, recursive: true);
        }
    }

    [Fact]
    public void IsUnderAllowedRoot_FileInsideRoot_IsAllowed()
    {
        Assert.True(AudioEndpoints.IsUnderAllowedRoot(Path.Combine(_data, "a.wav"), [_data]));
    }

    [Fact]
    public void IsUnderAllowedRoot_SiblingWithSharedPrefix_IsRejected()
    {
        Assert.False(AudioEndpoints.IsUnderAllowedRoot(Path.Combine(_data2, "a.wav"), [_data]));
    }

    [Fact]
    public void IsUnderAllowedRoot_RootWithTrailingSeparators_IsNormalized()
    {
        var sep = Path.DirectorySeparatorChar.ToString();
        Assert.True(AudioEndpoints.IsUnderAllowedRoot(Path.Combine(_data, "a.wav"), [_data + sep]));
        Assert.True(AudioEndpoints.IsUnderAllowedRoot(Path.Combine(_data, "a.wav"), [_data + sep + sep]));
        Assert.False(AudioEndpoints.IsUnderAllowedRoot(Path.Combine(_data2, "a.wav"), [_data + sep]));
    }

    [Fact]
    public void IsUnderAllowedRoot_ParentSegmentEscapingRoot_IsRejected()
    {
        var sep = Path.DirectorySeparatorChar;
        var escaping = _data + sep + ".." + sep + "data2" + sep + "a.wav";
        Assert.False(AudioEndpoints.IsUnderAllowedRoot(escaping, [_data]));
    }

    [Fact]
    public void IsUnderAllowedRoot_ParentSegmentStayingInsideRoot_IsAllowed()
    {
        var sep = Path.DirectorySeparatorChar;
        var inside = _data + sep + "sub" + sep + ".." + sep + "a.wav";
        Assert.True(AudioEndpoints.IsUnderAllowedRoot(inside, [_data]));
    }

    [Fact]
    public void IsUnderAllowedRoot_NoRoots_RejectsEverything()
    {
        Assert.False(AudioEndpoints.IsUnderAllowedRoot(Path.Combine(_data, "a.wav"), []));
    }

    [Fact]
    public void IsUnderAllowedRoot_FileSymlinkInsideRootPointingOutside_IsRejected()
    {
        if (OperatingSystem.IsWindows()) { return; }
        var outside = Path.Combine(_data2, "secret.wav");
        File.WriteAllText(outside, "x");
        var link = Path.Combine(_data, "link.wav");
        File.CreateSymbolicLink(link, outside);

        Assert.False(AudioEndpoints.IsUnderAllowedRoot(link, [_data]));
    }

    [Fact]
    public void IsUnderAllowedRoot_DirectorySymlinkInsideRootPointingOutside_IsRejected()
    {
        if (OperatingSystem.IsWindows()) { return; }
        var link = Path.Combine(_data, "linked");
        Directory.CreateSymbolicLink(link, _data2);
        File.WriteAllText(Path.Combine(_data2, "secret.wav"), "x");

        Assert.False(AudioEndpoints.IsUnderAllowedRoot(Path.Combine(link, "secret.wav"), [_data]));
    }

    [Fact]
    public void IsUnderAllowedRoot_RootItselfIsSymlink_IsResolved()
    {
        if (OperatingSystem.IsWindows()) { return; }
        var rootLink = Path.Combine(_base, "data-link");
        Directory.CreateSymbolicLink(rootLink, _data);

        Assert.True(AudioEndpoints.IsUnderAllowedRoot(Path.Combine(_data, "a.wav"), [rootLink]));
    }

    [Fact]
    public void IsUnderAllowedRoot_SymlinkLoop_IsRejected()
    {
        if (OperatingSystem.IsWindows()) { return; }
        var a = Path.Combine(_data, "a");
        var b = Path.Combine(_data, "b");
        File.CreateSymbolicLink(a, b);
        File.CreateSymbolicLink(b, a);

        Assert.False(AudioEndpoints.IsUnderAllowedRoot(a, [_data]));
    }

    [Fact]
    public void IsRegularFile_RegularFile_IsTrue()
    {
        var file = Path.Combine(_data, "a.wav");
        File.WriteAllText(file, "x");

        Assert.True(SourcePaths.IsRegularFile(file));
    }

    [Fact]
    public void IsRegularFile_DirectoryMissingOrDeviceOrFifo_IsFalse()
    {
        Assert.False(SourcePaths.IsRegularFile(_data));
        Assert.False(SourcePaths.IsRegularFile(Path.Combine(_data, "missing.wav")));
        if (OperatingSystem.IsWindows()) { return; }

        Assert.False(SourcePaths.IsRegularFile("/dev/null"));

        var fifo = Path.Combine(_data, "pipe.wav");
        using (var mkfifo = Process.Start("mkfifo", fifo)!)
        {
            mkfifo.WaitForExit();
            Assert.Equal(0, mkfifo.ExitCode);
        }

        Assert.False(SourcePaths.IsRegularFile(fifo));
    }
}
