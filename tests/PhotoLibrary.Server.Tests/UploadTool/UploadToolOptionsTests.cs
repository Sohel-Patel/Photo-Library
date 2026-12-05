using PhotoLibrary.Core.Tests;
using PhotoLibrary.UploadTool;

namespace PhotoLibrary.Server.Tests.UploadTool;

/// <summary>Reading the upload tool's command-line arguments.</summary>
public sealed class UploadToolOptionsTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public UploadToolOptionsTests()
    {
        Directory.CreateDirectory(_folder.Path);
    }

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void AllArguments_AreRead()
    {
        var ok = UploadToolOptions.TryParse(
            ["--server", "http://192.168.1.20:5080", "--user", "suhel", "--folder", _folder.Path,
             "--recursive", "--device", "My PC", "--chunk-mb", "4", "--check-batch", "100"],
            out var options, out var error);

        Assert.True(ok, error);
        Assert.Equal(new Uri("http://192.168.1.20:5080/"), options!.Server);
        Assert.Equal("suhel", options.UserName);
        Assert.Equal(_folder.Path, options.Folder);
        Assert.True(options.Recursive);
        Assert.Equal("My PC", options.DeviceName);
        Assert.Equal(4 * 1024 * 1024, options.ChunkSizeBytes);
        Assert.Equal(100, options.CheckBatchSize);
    }

    [Fact]
    public void OptionalArguments_HaveDefaults()
    {
        var ok = UploadToolOptions.TryParse(
            ["--server", "http://localhost:5080", "--user", "suhel", "--folder", _folder.Path],
            out var options, out _);

        Assert.True(ok);
        Assert.False(options!.Recursive);
        Assert.StartsWith("Upload tool on ", options.DeviceName);
        Assert.Equal(8 * 1024 * 1024, options.ChunkSizeBytes);
        Assert.Equal(500, options.CheckBatchSize);
    }

    [Fact]
    public void ServerWithPath_KeepsThePathForApiCalls()
    {
        UploadToolOptions.TryParse(
            ["--server", "https://example.org/photos", "--user", "suhel", "--folder", _folder.Path],
            out var options, out _);

        // Ends with "/", so "api/v1/..." goes to https://example.org/photos/api/v1/...
        Assert.Equal("https://example.org/photos/api/v1/assets/check", new Uri(options!.Server, "api/v1/assets/check").AbsoluteUri);
    }

    [Fact]
    public void MissingRequiredArgument_GivesError()
    {
        var ok = UploadToolOptions.TryParse(["--server", "http://localhost:5080", "--user", "suhel"], out _, out var error);

        Assert.False(ok);
        Assert.Contains("required", error);
    }

    [Theory]
    [InlineData("localhost:5080")]
    [InlineData("ftp://localhost")]
    public void ServerWithoutHttp_GivesError(string server)
    {
        var ok = UploadToolOptions.TryParse(["--server", server, "--user", "suhel", "--folder", _folder.Path], out _, out var error);

        Assert.False(ok);
        Assert.Contains("http://", error);
    }

    [Fact]
    public void FolderThatDoesNotExist_GivesError()
    {
        var missing = Path.Combine(_folder.Path, "nope");

        var ok = UploadToolOptions.TryParse(["--server", "http://localhost:5080", "--user", "suhel", "--folder", missing], out _, out var error);

        Assert.False(ok);
        Assert.Contains("does not exist", error);
    }

    [Theory]
    [InlineData("--chunk-mb", "0")]
    [InlineData("--chunk-mb", "abc")]
    [InlineData("--check-batch", "-5")]
    public void BadNumber_GivesError(string name, string value)
    {
        var ok = UploadToolOptions.TryParse(
            ["--server", "http://localhost:5080", "--user", "suhel", "--folder", _folder.Path, name, value],
            out _, out var error);

        Assert.False(ok);
        Assert.Contains(name, error);
    }

    [Fact]
    public void UnknownArgument_GivesError()
    {
        var ok = UploadToolOptions.TryParse(["--password", "secret"], out _, out var error);

        Assert.False(ok);
        Assert.Contains("Unknown argument '--password'", error);
    }
}
