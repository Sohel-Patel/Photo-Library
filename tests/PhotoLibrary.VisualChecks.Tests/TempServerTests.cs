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

/// <summary>Which server the wizard check starts: the Debug build, or the self-contained build (task 4.1b).</summary>
public sealed class TempServerExeTests
{
    [Fact]
    public void WithoutAnExe_TheDebugServerIsStartedWithDotnetRun()
    {
        var (program, arguments, folder) = TempServer.BuildCommand(@"C:\repo", @"C:\temp\config.json", serverExe: null);

        Assert.Equal("dotnet", program);
        Assert.Contains("--no-build", arguments);
        Assert.Equal(@"C:\repo", folder);
    }

    [Fact]
    public void WithAnExe_ThePublishedServerIsStartedAloneInItsOwnFolder()
    {
        var (program, arguments, folder) = TempServer.BuildCommand(@"C:\repo", @"C:\temp\config.json", @"C:\pub\PhotoLibrary.Server.exe");

        Assert.Equal(@"C:\pub\PhotoLibrary.Server.exe", program);
        Assert.Equal(["--ConfigFile", @"C:\temp\config.json", "--AnnounceOnNetwork", "false", "--HttpsPort", "0"], arguments);
        Assert.Equal(@"C:\pub", folder);
    }

    [Fact]
    public void AlsoWithAnExe_TheTempConfigFileIsAlwaysGiven_SoTheRealProgramDataConfigIsNeverRead()
    {
        var (_, arguments, _) = TempServer.BuildCommand(@"C:\repo", @"C:\temp\config.json", @"C:\pub\PhotoLibrary.Server.exe");

        Assert.Contains("--ConfigFile", arguments);
    }

    [Fact]
    public void DebugServer_RunsAsDevelopment_PublishedExe_AsProduction()
    {
        Assert.Equal("Development", TempServer.EnvironmentFor(serverExe: null));
        Assert.Equal("Production", TempServer.EnvironmentFor(@"C:\pub\PhotoLibrary.Server.exe"));
    }

    [Fact]
    public void AnExePathThatDoesNotExist_StopsTheCheck_InsteadOfTestingTheDebugBuild()
    {
        var before = Environment.GetEnvironmentVariable(TempServer.ServerExeVariable);
        try
        {
            Environment.SetEnvironmentVariable(TempServer.ServerExeVariable, @"C:\does-not-exist\PhotoLibrary.Server.exe");
            Assert.Throws<VisualCheckException>(TempServer.ReadServerExe);
        }
        finally
        {
            Environment.SetEnvironmentVariable(TempServer.ServerExeVariable, before);
        }
    }
}
