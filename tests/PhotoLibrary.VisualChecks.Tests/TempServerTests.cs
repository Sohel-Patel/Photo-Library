using PhotoLibrary.VisualChecks;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>The temporary server that the setup wizard checks start (never started in these tests).</summary>
public sealed class TempServerTests
{
    [Fact]
    public void TempServerConfig_HasEmptyStorageRootAndThePort()
    {
        var json = System.Text.Json.JsonDocument.Parse(TempServer.BuildConfigJson(5091)).RootElement;

        Assert.Equal("", json.GetProperty("StorageRoot").GetString()); // empty: the server starts in setup mode
        Assert.Equal(5091, json.GetProperty("Port").GetInt32());
    }

    [Fact]
    public void RepoRoot_IsFoundFromTheTestFolder()
    {
        var root = TempServer.FindRepoRoot(AppContext.BaseDirectory);

        Assert.True(File.Exists(Path.Combine(root, "PhotoLibrary.slnx")));
    }

    [Fact]
    public void RepoRoot_IsNotFoundOutsideTheRepository()
    {
        var outside = Path.GetPathRoot(Path.GetTempPath())!;

        Assert.Throws<VisualCheckException>(() => TempServer.FindRepoRoot(outside));
    }
}
