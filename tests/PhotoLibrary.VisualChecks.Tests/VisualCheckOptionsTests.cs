using PhotoLibrary.VisualChecks;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>Reading the visual-check tool's command-line arguments.</summary>
public sealed class VisualCheckOptionsTests
{
    private static readonly string[] KnownChecks = ["2.1d", "2.2"];
    private static readonly string Pictures = Path.Combine(Path.GetTempPath(), "Pictures");

    [Fact]
    public void ServerAndCheck_AreRead_AndScreenshotsGoToPicturesFolder()
    {
        var ok = VisualCheckOptions.TryParse(["--server", "http://localhost:5080", "--check", "2.1d"], KnownChecks, Pictures, out var options, out var error);

        Assert.True(ok, error);
        Assert.Equal(new Uri("http://localhost:5080/"), options!.Server);
        Assert.Equal("2.1d", options.CheckName);
        Assert.Equal(Path.Combine(Pictures, "PhotoLibrary-visual-checks", "2.1d"), options.OutputFolder);
    }

    [Fact]
    public void ScreenshotFolder_CanBeChosen()
    {
        var folder = Path.Combine(Path.GetTempPath(), "my-shots");

        var ok = VisualCheckOptions.TryParse(["--server", "http://localhost:5080", "--check", "2.1d", "--out", folder], KnownChecks, Pictures, out var options, out _);

        Assert.True(ok);
        Assert.Equal(folder, options!.OutputFolder);
    }

    [Fact]
    public void CheckName_IgnoresUpperAndLowerCase()
    {
        string[] checks = ["signed-links"];

        var ok = VisualCheckOptions.TryParse(["--server", "http://localhost:5080", "--check", "Signed-Links"], checks, Pictures, out var options, out _);

        Assert.True(ok);
        Assert.Equal("signed-links", options!.CheckName);
    }

    [Fact]
    public void UnknownCheck_IsAnError_ThatListsTheKnownChecks()
    {
        var ok = VisualCheckOptions.TryParse(["--server", "http://localhost:5080", "--check", "9.9"], KnownChecks, Pictures, out _, out var error);

        Assert.False(ok);
        Assert.Contains("2.1d, 2.2", error);
    }

    [Theory]
    [InlineData("--check", "2.1d")]
    [InlineData("--server", "http://localhost:5080")]
    public void MissingServerOrCheck_IsAnError(string name, string value)
    {
        var ok = VisualCheckOptions.TryParse([name, value], KnownChecks, Pictures, out _, out var error);

        Assert.False(ok);
        Assert.Contains("required", error);
    }

    [Theory]
    [InlineData("localhost:5080")]
    [InlineData("ftp://localhost")]
    public void ServerThatIsNotAWebAddress_IsAnError(string server)
    {
        var ok = VisualCheckOptions.TryParse(["--server", server, "--check", "2.1d"], KnownChecks, Pictures, out _, out var error);

        Assert.False(ok);
        Assert.Contains("http://", error);
    }

    [Fact]
    public void UnknownArgument_IsAnError()
    {
        var ok = VisualCheckOptions.TryParse(["--server", "http://localhost:5080", "--check", "2.1d", "--colour", "red"], KnownChecks, Pictures, out _, out var error);

        Assert.False(ok);
        Assert.Contains("--colour", error);
    }
}
