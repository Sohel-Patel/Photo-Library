using System.Security.Cryptography;
using PhotoLibrary.VisualChecks.Checks;
using PhotoLibrary.VisualChecks.Windows;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>Task 5.4h: the one-run switch of checks 4.1 Part B and 4.9 Part B, and putting the installed server back. Nothing is installed here.</summary>
public sealed class InstalledServerKeeperTests
{
    private static readonly DateOnly Today = new(2026, 12, 31);

    private static readonly InstalledServer Before = new("0.4.1", "aa", "service", "rules", "bb", 5090, Guid.Parse("11111111-1111-1111-1111-111111111111"), "library",
        new Dictionary<string, string> { ["library/a.jpg"] = "1 bytes" });

    private static string Read(params string[] path) => File.ReadAllText(Path.Combine([LocalFolders.RepoRoot, .. path]));

    [Theory]
    [InlineData("2026-12-31", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("1", false)]
    [InlineData("2026-12-30", false)] // forgotten since yesterday
    [InlineData("31.12.2026", false)]
    public void TheSwitch_WorksOnlyWithTodaysDate(string? value, bool allowed)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(allowed, InstalledServerKeeper.IsAllowed(value, Today));
        }
    }

    [Fact]
    public void WithTheServerAside_OnlyItsLibraryFolderIsAllowed_EverythingElseStillStopsTheCheck()
    {
        var clean = new MachineState(false, false, 0, false, false, false, false, false, HomeLibraryExists: true);

        Assert.Empty(clean.ReasonsNotToStart(5092, installedServerIsAside: true));
        Assert.Single(clean.ReasonsNotToStart(5092)); // the default stays: refuse
        Assert.Single((clean with { ServiceExists = true }).ReasonsNotToStart(5092, installedServerIsAside: true));
        Assert.Single((clean with { ConfigFileExists = true }).ReasonsNotToStart(5092, installedServerIsAside: true));
        Assert.Single((clean with { HomePortAnswers = true }).ReasonsNotToStart(5092, installedServerIsAside: true));
        Assert.Single((clean with { PortAnswers = true }).ReasonsNotToStart(5092, installedServerIsAside: true));
    }

    [Fact]
    public void TheServerIsBack_OnlyWhenVersionConfigAndLibraryAreTheSame()
    {
        Assert.Empty(InstalledServer.Differences(Before, Before with { LibraryFiles = new Dictionary<string, string>(Before.LibraryFiles) }));
        Assert.Single(InstalledServer.Differences(Before, Before with { Version = "0.6.0" }));
        Assert.Single(InstalledServer.Differences(Before, Before with { ConfigSha256 = "cc" }));
        Assert.Single(InstalledServer.Differences(Before, Before with { ServerId = Guid.NewGuid() }));
        Assert.Single(InstalledServer.Differences(Before, Before with { LibraryFiles = new Dictionary<string, string>() }));
        Assert.Single(InstalledServer.Differences(Before, Before with { LibraryFiles = new Dictionary<string, string> { ["library/a.jpg"] = "2 bytes" } }));
    }

    [Fact]
    public void AChangedServerKey_IsReported()
    {
        Assert.Single(InstalledServer.Differences(Before with { ServerKeySha256 = "aa" }, Before with { ServerKeySha256 = "bb" }));
    }

    [Fact]
    public void KeyCopies_AreTheFilesInTheServiceProfile()
    {
        var profile = Directory.CreateTempSubdirectory("pl-profile-").FullName;
        try
        {
            Assert.Empty(InstalledServiceCheck.KeyCopies(profile));
            var keys = Directory.CreateDirectory(Path.Combine(profile, "AppData", "Roaming", "Microsoft", "Crypto", "Keys")).FullName;
            File.WriteAllText(Path.Combine(keys, "one"), "x");
            Assert.Single(InstalledServiceCheck.KeyCopies(profile));
        }
        finally
        {
            Directory.Delete(profile, recursive: true);
        }
    }

    [Fact]
    public void ANewPhotoOfAPhone_IsNotAProblem()
    {
        var after = Before with { LibraryFiles = new Dictionary<string, string>(Before.LibraryFiles) { ["library/b.jpg"] = "5 bytes" } };

        Assert.Empty(InstalledServer.Differences(Before, after));
    }

    [Fact]
    public void TheOldInstaller_IsUsedOnly_WhenItIsTheOneThatWasPublished()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var root = Directory.CreateTempSubdirectory("pl-release-").FullName;
        try
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, "release-0.4.1", "download")).FullName;
            var installer = Path.Combine(folder, "PhotoLibrary-Setup-0.4.1.exe");
            var sums = Path.Combine(folder, "SHA256SUMS.txt");
            File.WriteAllText(installer, "made up");
            Assert.Null(InstalledServerKeeper.FindInstaller(root, "0.4.1")); // no list

            File.WriteAllText(sums, $"{new string('0', 64)}  PhotoLibrary-Setup-0.4.1.exe\n");
            Assert.Null(InstalledServerKeeper.FindInstaller(root, "0.4.1")); // another file

            File.WriteAllText(sums, $"{Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(installer)))}  PhotoLibrary-Setup-0.4.1.exe\n");
            Assert.Equal(installer, InstalledServerKeeper.FindInstaller(root, "0.4.1"));
            Assert.Null(InstalledServerKeeper.FindInstaller(root, "0.4.0"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void TheConfigOfTheInstalledServer_GivesItsPortAndLibrary()
    {
        Assert.Equal((5090, "x:/photos"), InstalledServer.ReadConfig("""{ "Port": 5090, "StorageRoot": "x:/photos", "LibraryId": "a" }"""));
        Assert.Equal((5080, "x:/photos"), InstalledServer.ReadConfig("""{ "storageRoot": "x:/photos" }""")); // the server's default port
        Assert.Throws<VisualCheckException>(() => InstalledServer.ReadConfig("""{ "Port": 5090 }"""));
    }

    [Fact]
    public void TheAdministratorPart_GetsTheSwitchInItsCommandLine()
    {
        var (_, arguments) = WindowsServiceCheck.BuildElevatedCommand("tool.exe", null, new Uri("http://localhost:5091/"), "out", "b.log",
            new Dictionary<string, string> { ["PL_CHECK_OVER_INSTALLED_SERVER"] = "2026-12-31" });

        Assert.StartsWith("/s /c \"set \"PL_CHECK_OVER_INSTALLED_SERVER=2026-12-31\"&& \"tool.exe\" --server", arguments);
    }

    [Fact]
    public void TheAddressHelper_RefusesNextToAnInstalledServer_UnlessItIsTold()
    {
        Assert.DoesNotContain("NextToInstalledServer", AddressChanger.BuildArguments("a", 1, "1", "b", "c", 2), StringComparison.Ordinal);
        Assert.EndsWith(" -NextToInstalledServer", AddressChanger.BuildArguments("a", 1, "1", "b", "c", 2, nextToInstalledServer: true), StringComparison.Ordinal);

        var script = Read("tools", "PhotoLibrary.VisualChecks", "Windows", "change-address.ps1");
        Assert.Contains("if (-not $NextToInstalledServer -and ((Get-Service -Name 'PhotoLibrary'", script, StringComparison.Ordinal);
    }

    [Fact]
    public void FirewallRule_MustHaveExactlyTheTwoPorts()
    {
        static FirewallRule Rule(string ports) => new("True", "Inbound", "Allow", "Private", "TCP", ports, "server.exe");

        Assert.True(Rule("5092,5093").IsPrivateOnlyRuleFor(5092, "server.exe", 5093));
        Assert.True(Rule("5093,5092").IsPrivateOnlyRuleFor(5092, "server.exe", 5093));
        Assert.False(Rule("5092").IsPrivateOnlyRuleFor(5092, "server.exe", 5093));
        Assert.False(Rule("5092,5093,22").IsPrivateOnlyRuleFor(5092, "server.exe", 5093));
        Assert.False(Rule("5092,5093").IsPrivateOnlyRuleFor(5092, "server.exe"));
        Assert.False(Rule("Any").IsPrivateOnlyRuleFor(5092, "server.exe", 5093));
    }

    [Fact]
    public void TheCopiedLibraryStep_UsesTheReadmesOwnCommand()
    {
        Assert.Contains(string.Join(' ', InstalledServiceCheck.KeyCopyArguments), Read("README.md"), StringComparison.Ordinal);
    }

    [Fact]
    public void PartBsPorts_AreNeverTheOnesOfTheDevServerOrTheFamilysServer()
    {
        Assert.Equal(5093, InstalledServiceCheck.HttpsPort);
        Assert.DoesNotContain(InstalledServiceCheck.HttpsPort, new[] { InstalledServiceCheck.Port, 5080, 5090, 5091, InstalledServiceCheck.DefaultHttpsPort });
        Assert.Contains($"\"HttpsPort\": {InstalledServiceCheck.DefaultHttpsPort}", Read("src", "PhotoLibrary.Server", "appsettings.json"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheSafeCopy_WaitsUntilTheServiceIsReallyStopped()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // The first real run (2026-12-31): the copy began while "sc stop" was still going on, and the database was in use.
        var states = new Queue<ServiceStatus>(
        [
            new(true, ServiceStatus.Running, 0, 42),
            new(true, 3, 0, 42), // stop pending
            new(true, ServiceStatus.Stopped, 0, 0), // the service manager says stopped, the process still closes its files
            new(true, ServiceStatus.Stopped, 0, 0),
        ]);
        var stops = 0;
        var looks = 0;

        await InstalledServerKeeper.StopAndWaitAsync(
            () => Task.FromResult(states.Dequeue()),
            () => { stops++; return Task.CompletedTask; },
            id => id == 42 && ++looks == 1,
            TimeSpan.FromSeconds(30), TimeSpan.Zero, CancellationToken.None);

        Assert.Equal(1, stops);
        Assert.Empty(states);
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task AServiceThatDoesNotStop_EndsWithAPlainMessage()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var error = await Assert.ThrowsAsync<VisualCheckException>(() => InstalledServerKeeper.StopAndWaitAsync(
            () => Task.FromResult(new ServiceStatus(true, ServiceStatus.Running, 0, 42)),
            () => Task.CompletedTask,
            _ => true,
            TimeSpan.Zero, TimeSpan.Zero, CancellationToken.None));

        Assert.Contains("did not stop", error.Message, StringComparison.Ordinal);
    }
}
