using WaveformPeaks.Server;

namespace WaveformPeaks.Tests;

public sealed class ErrorRedactorTests
{
    private const string DataDir = "/app/data";

    [Fact]
    public void Redact_SourcePath_ReplacedWithSourcePlaceholder()
    {
        var result = ErrorRedactor.Redact("Could not find file '/srv/a/b.wav'.", "/srv/a/b.wav", DataDir);
        Assert.Equal("Could not find file '<source>'.", result);
    }

    [Fact]
    public void Redact_DataDirectoryPath_ReplacedWithDataPlaceholder()
    {
        var result = ErrorRedactor.Redact("/app/data/uploads/x.mp3", null, DataDir);
        Assert.Equal("<data>/uploads/x.mp3", result);
    }

    [Fact]
    public void Redact_DataDirectorySibling_IsNotTreatedAsDataDirectory()
    {
        var result = ErrorRedactor.Redact("/app/data2/x.mp3", null, DataDir);
        Assert.Equal("<path>", result);
    }

    [Fact]
    public void Redact_WindowsPath_ReplacedWithPathPlaceholder()
    {
        var result = ErrorRedactor.Redact("C:\\Users\\bob\\x.wav", null, DataDir);
        Assert.Equal("<path>", result);
    }

    [Fact]
    public void Redact_PosixPath_ReplacedWithPathPlaceholder()
    {
        var result = ErrorRedactor.Redact("Access denied: /srv/other/secret.wav", null, DataDir);
        Assert.Equal("Access denied: <path>", result);
    }

    [Fact]
    public void Redact_MessageWithoutPaths_IsUnchanged()
    {
        const string message = "Unsupported sample format: 1/2 bit depth";
        Assert.Equal(message, ErrorRedactor.Redact(message, "/srv/a/b.wav", DataDir));
    }

    [Fact]
    public void Redact_Null_ReturnsNull()
    {
        Assert.Null(ErrorRedactor.Redact(null, "/srv/a/b.wav", DataDir));
    }
}
