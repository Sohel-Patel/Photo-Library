using PhotoLibrary.VisualChecks;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>
/// The server that runs on a temp copy of the dev library (check 2.6). Its safety rule is the most important part:
/// it must never be started on a storage root outside the temp folder of the checks. No server is started here.
/// </summary>
public sealed class CopyServerTests
{
    private static readonly string TempParent = Path.Combine(Path.GetTempPath(), StorageCopy.ParentFolderName);

    [Fact]
    public void CopyServer_RefusesAStorageRootOutsideTheTempFolder()
    {
        var devData = Path.Combine(TempServerRepoRoot(), ".devdata");

        var error = Assert.Throws<VisualCheckException>(() => CopyServer.EnsureInsideTempFolder(devData, TempParent));

        Assert.Contains("refuses to start", error.Message);
    }

    [Fact]
    public void CopyServer_RefusesAFolderThatOnlyLooksLikeTheTempFolder()
    {
        var lookAlike = TempParent + "-other" + Path.DirectorySeparatorChar + "2.6-abc" + Path.DirectorySeparatorChar + "storage";
        var escapes = Path.Combine(TempParent, "2.6-abc", "..", "..", "somewhere", "storage");

        Assert.Throws<VisualCheckException>(() => CopyServer.EnsureInsideTempFolder(lookAlike, TempParent));
        Assert.Throws<VisualCheckException>(() => CopyServer.EnsureInsideTempFolder(escapes, TempParent));
    }

    [Fact]
    public void CopyServer_RefusesTheTempFolderItself()
    {
        Assert.Throws<VisualCheckException>(() => CopyServer.EnsureInsideTempFolder(TempParent, TempParent));
    }

    [Fact]
    public void CopyServer_AcceptsTheStorageOfACopy()
    {
        var storage = Path.Combine(TempParent, "2.6-" + Guid.NewGuid().ToString("N"), "storage");

        CopyServer.EnsureInsideTempFolder(storage, TempParent);
    }

    [Fact]
    public void CopyServer_ConfigIsEmptyUnlessALibraryIdIsGiven()
    {
        var id = new string('a', 32);

        Assert.Equal("{ }", CopyServer.ConfigText(null));
        using var json = System.Text.Json.JsonDocument.Parse(CopyServer.ConfigText(id));
        Assert.Equal(id, json.RootElement.GetProperty("LibraryId").GetString());
    }

    [Fact]
    public void CopyServer_ArgumentsUseTheCopyAndStayOnThisComputer()
    {
        var arguments = CopyServer.BuildArguments(@"C:\t\config.json", @"C:\t\storage", 51234, ["--AssetPageSize", "5"]);

        Assert.Equal(["--ConfigFile", @"C:\t\config.json"], arguments.Take(2));
        Assert.Contains("--StorageRoot", arguments);
        Assert.Equal(@"C:\t\storage", arguments[arguments.ToList().IndexOf("--StorageRoot") + 1]);
        Assert.Equal("51234", arguments[arguments.ToList().IndexOf("--Port") + 1]);
        Assert.Equal("false", arguments[arguments.ToList().IndexOf("--ListenOnNetwork") + 1]);
        Assert.Equal(["--AssetPageSize", "5"], arguments.TakeLast(2));
        Assert.DoesNotContain(arguments, argument => argument.Contains(".devdata", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void CopyServer_ArgumentsGiveAnAddressForInvites_AndACheckCanPassItsOwnAfterIt()
    {
        var arguments = CopyServer.BuildArguments(@"C:	nfig.json", @"C:	storage", 51234, ["--PairingAddresses:0", "http://127.0.0.1:5999"]);

        var all = arguments.ToList();
        Assert.Equal("http://127.0.0.1:51234", all[all.IndexOf("--PairingAddresses:0") + 1]);
        Assert.True(all.LastIndexOf("--PairingAddresses:0") > all.IndexOf("--PairingAddresses:0")); // the check's own address comes later, so it wins
        Assert.Equal("http://127.0.0.1:5999", all[all.LastIndexOf("--PairingAddresses:0") + 1]);
    }

    // PL_SERVER_EXE (after the 0.2.0 bug): checks 4.6 and 3.R-web can run on the published exe instead of the Debug build.

    [Fact]
    public void CopyServer_WithoutAnExe_StartsTheDebugServerWithDotnetRun()
    {
        string[] serverArguments = ["--ConfigFile", @"C:\t\config.json", "--Port", "51234"];
        var (program, arguments, folder) = CopyServer.BuildCommand(@"C:\repo", serverArguments, serverExe: null);

        Assert.Equal("dotnet", program);
        Assert.Contains("--no-build", arguments);
        Assert.Equal(serverArguments, arguments.SkipWhile(argument => argument != "--").Skip(1));
        Assert.Equal(@"C:\repo", folder);
    }

    [Fact]
    public void CopyServer_WithAnExe_StartsThePublishedServerAloneInItsOwnFolder_WithTheSameServerArguments()
    {
        string[] serverArguments = ["--ConfigFile", @"C:\t\config.json", "--Port", "51234"];
        var (program, arguments, folder) = CopyServer.BuildCommand(@"C:\repo", serverArguments, @"C:\pub\PhotoLibrary.Server.exe");

        Assert.Equal(@"C:\pub\PhotoLibrary.Server.exe", program);
        Assert.Equal(serverArguments, arguments);
        Assert.Equal(@"C:\pub", folder);
    }

    private static string TempServerRepoRoot() => TempServer.FindRepoRoot(AppContext.BaseDirectory);
}
