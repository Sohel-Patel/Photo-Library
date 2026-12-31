using System.Text.Json;
using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.VisualChecks;
using PhotoLibrary.VisualChecks.Checks;
using PhotoLibrary.VisualChecks.Windows;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>Check 4.1 (task 4.1d): the parts that need no installation, no Administrator and no browser.</summary>
public sealed class WindowsServiceCheckTests
{
    private static string RepoRoot => TempServer.FindRepoRoot(AppContext.BaseDirectory);

    private static string InstallerScript => File.ReadAllText(Path.Combine(RepoRoot, "deploy", "windows", "PhotoLibrary.iss"));

    [Theory]
    [InlineData("1", true)]
    [InlineData(" 1 ", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("0", false)]
    [InlineData("yes", false)]
    public void PartB_RunsOnlyWhenTheOwnerVariableIsExactlyOne(string? value, bool runs)
    {
        Assert.Equal(runs, WindowsServiceCheck.OwnerIsPresent(value));
    }

    [Fact]
    public void StepA6_GivesTheServerAPathWithNoFfmpegInIt()
    {
        var root = Directory.CreateTempSubdirectory("pl-path-").FullName;
        try
        {
            var with = Directory.CreateDirectory(Path.Combine(root, "with")).FullName;
            var without = Directory.CreateDirectory(Path.Combine(root, "without")).FullName;
            File.WriteAllText(Path.Combine(with, OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg"), "made up");

            var path = string.Join(Path.PathSeparator, $"\"{with}\"", without, with);

            Assert.Equal(without, WindowsServiceCheck.PathWithoutFfmpeg(path));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void VideoSteps_TellTheInstalledFfmpegFromAnyOtherOne()
    {
        const string installed = @"C:\Program Files\PhotoLibrary\ffmpeg\ffmpeg.exe";
        var good = $"[INF] FFmpeg found: ffmpeg version 9.1 ({installed})";
        var other = @"[INF] FFmpeg found: ffmpeg version 9.1 (C:\tools\ffmpeg.exe)";

        Assert.True(InstalledServiceCheck.NamesOnlyThisFfmpeg(["[INF] started", good], installed));
        Assert.False(InstalledServiceCheck.NamesOnlyThisFfmpeg([good, other], installed));
        Assert.False(InstalledServiceCheck.NamesOnlyThisFfmpeg(["[INF] FFmpeg not found"], installed));
    }

    [Fact]
    public void VideoSteps_FindTheVideosTheWayTheServerNamesThem()
    {
        static AssetSummary Item(string type) =>
            new(Guid.NewGuid(), type, "", "", 1, null, null, null, DateTime.UtcNow, DateTime.Now, "Pending", false, new AssetUrls(null, null, ""));

        var videos = InstalledServiceCheck.VideosOf([Item("Photo"), Item("Video"), Item("Video")]);

        Assert.Equal(2, videos.Count);
    }

    [Fact]
    public void VideoSteps_NoticeAFileThatIsGoneOrChanged()
    {
        var root = Directory.CreateTempSubdirectory("pl-kept-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "2026"));
            File.WriteAllText(Path.Combine(root, "2026", "kept.mp4"), "one");
            File.WriteAllText(Path.Combine(root, "changed.webp"), "two");
            File.WriteAllText(Path.Combine(root, "gone.webp"), "three");
            var before = InstalledServiceCheck.Fingerprints(root);

            File.WriteAllText(Path.Combine(root, "changed.webp"), "TWO");
            File.Delete(Path.Combine(root, "gone.webp"));

            Assert.Equal(["changed.webp", "gone.webp"], InstalledServiceCheck.GoneOrChanged(before, InstalledServiceCheck.Fingerprints(root)));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void VideoSteps_AskFfmpegForTheRightCodec()
    {
        Assert.Contains("libx264", FfmpegTools.EncoderArguments("libx264"));
        Assert.Contains("hvc1", FfmpegTools.EncoderArguments("libx265"));
        Assert.Contains("-frames:v", FfmpegTools.EncoderArguments("mjpeg"));
    }

    [Fact]
    public void PartB_UsesPort5092_NeverTheDevServersPort()
    {
        var defaults = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot, "src", "PhotoLibrary.Server", "appsettings.json")));

        Assert.Equal(5092, InstalledServiceCheck.Port);
        Assert.NotEqual(InstalledServiceCheck.Port, defaults.RootElement.GetProperty("Port").GetInt32());
    }

    [Fact]
    public void RecoverySettings_AreReadFromTheRegistryBytes()
    {
        // The value Windows writes for "sc failure ... reset= 3600 actions= restart/5000/restart/60000/restart/60000".
        var data = new List<byte>();
        foreach (var number in new[] { 3600, 0, 0, 3, 20, 1, 5000, 1, 60000, 1, 60000 })
        {
            data.AddRange(BitConverter.GetBytes(number));
        }

        var actions = FailureActions.Parse([.. data]);

        Assert.NotNull(actions);
        Assert.Equal(3600, actions.ResetSeconds);
        Assert.Equal([(1, 5000), (1, 60000), (1, 60000)], actions.Actions);
    }

    [Fact]
    public void RecoverySettings_ThatAreCutShort_AreNotRead()
    {
        Assert.Null(FailureActions.Parse(null));
        Assert.Null(FailureActions.Parse(new byte[12]));
        Assert.Null(FailureActions.Parse([.. BitConverter.GetBytes(3600), .. new byte[8], .. BitConverter.GetBytes(3), .. new byte[4]])); // says 3 actions, has none
    }

    [Fact]
    public void ServiceStatus_IsReadFromScQueryEx()
    {
        const string output = """

            SERVICE_NAME: PhotoLibrary
                    TYPE               : 10  WIN32_OWN_PROCESS
                    STATE              : 1  STOPPED
                    WIN32_EXIT_CODE    : 3  (0x3)
                    SERVICE_EXIT_CODE  : 0  (0x0)
                    CHECKPOINT         : 0x0
                    WAIT_HINT          : 0x0
                    PID                : 0
                    FLAGS              :
            """;

        var status = ServiceStatus.Parse(output);

        Assert.True(status.Exists);
        Assert.Equal(ServiceStatus.Stopped, status.State);
        Assert.Equal(3, status.ExitCode);
        Assert.Equal(0, status.ProcessId);
    }

    [Fact]
    public void ServiceStatus_OfARunningService_HasItsProcessId()
    {
        var status = ServiceStatus.Parse("STATE              : 4  RUNNING\nWIN32_EXIT_CODE    : 0  (0x0)\nPID                : 2604\n");

        Assert.Equal(ServiceStatus.Running, status.State);
        Assert.Equal(2604, status.ProcessId);
    }

    [Fact]
    public void FirewallRule_PrivateOnlyForThePortAndProgram_IsAccepted()
    {
        var rules = FirewallRule.ParseList("""[{"Enabled":"True","Direction":"Inbound","Action":"Allow","Profile":"Private","Protocol":"TCP","LocalPort":"5092","Program":"C:\\Program Files\\PhotoLibrary\\PhotoLibrary.Server.exe"}]""");

        Assert.Single(rules);
        Assert.True(rules[0].IsPrivateOnlyRuleFor(5092, @"C:\Program Files\PhotoLibrary\PhotoLibrary.Server.exe"));
    }

    [Theory]
    [InlineData("Public", "5092", "True")]
    [InlineData("Private, Public", "5092", "True")]
    [InlineData("Any", "5092", "True")]
    [InlineData("Private", "5080", "True")]
    [InlineData("Private", "5092", "False")]
    public void FirewallRule_OnAnotherProfileOrPortOrSwitchedOff_IsRefused(string profile, string port, string enabled)
    {
        var rule = new FirewallRule(enabled, "Inbound", "Allow", profile, "TCP", port, @"C:\Program Files\PhotoLibrary\PhotoLibrary.Server.exe");

        Assert.False(rule.IsPrivateOnlyRuleFor(5092, @"C:\Program Files\PhotoLibrary\PhotoLibrary.Server.exe"));
    }

    [Fact]
    public void FirewallRules_NoneFound_IsAnEmptyList()
    {
        Assert.Empty(FirewallRule.ParseList("[]"));
        Assert.Empty(FirewallRule.ParseList(""));
    }

    [Fact]
    public void PartB_RefusesToStartNextToARealInstallation()
    {
        var clean = new MachineState(false, false, 0, true, false, false, false, false);
        var installed = clean with { ServiceExists = true, ConfigFileExists = true, FirewallRules = 1 };

        Assert.Empty(clean.ReasonsNotToStart(5092)); // an Event Log source alone is saved and put back, not a reason
        Assert.Equal(3, installed.ReasonsNotToStart(5092).Count);
    }

    [Fact]
    public void PartB_RefusesToStartOnThePcThatHoldsTheFamilysRealLibraryOrService()
    {
        var clean = new MachineState(false, false, 0, false, false, false, false, false);

        Assert.Equal("PhotoLibraryHome", InstalledNames.HomeLibraryFolderName);
        Assert.Equal(5090, InstalledNames.HomePort);
        Assert.Single((clean with { HomeLibraryExists = true }).ReasonsNotToStart(5092));
        Assert.Single((clean with { HomePortAnswers = true }).ReasonsNotToStart(5092));
    }

    [Fact]
    public void PartB_RefusesToStart_WhenOnlyTheConfigFileExists_BecauseTheServiceCanBeGoneForAWhile()
    {
        var reinstalling = new MachineState(false, false, 0, false, false, ConfigFileExists: true, false, false);

        Assert.Single(reinstalling.ReasonsNotToStart(5092));
    }

    [Theory]
    [InlineData("CLAUDE.md")]
    [InlineData("docs/developer-guide.md")]
    public void FamilyServerRules_AlsoApply_WhenOnlyTheConfigFileExists(string file)
    {
        var text = File.ReadAllText(Path.Combine(RepoRoot, file));

        Assert.Contains("sc.exe query PhotoLibrary", text);
        Assert.Contains("""Test-Path "$env:ProgramData\PhotoLibrary\config.json" """.TrimEnd(), text);
        Assert.Matches(@"service `PhotoLibrary` exists(\*\*)?\s+(\*\*)?(OR|or)(\*\*)?\s+(the )?file", text);
    }

    [Fact]
    public void FamilyLibraryFolder_IsFoundOnAnyDrive_WhateverItsLetter()
    {
        var pretendDrives = Directory.CreateTempSubdirectory("pl-drives-").FullName;
        try
        {
            var empty = Directory.CreateDirectory(Path.Combine(pretendDrives, "first")).FullName;
            var family = Directory.CreateDirectory(Path.Combine(pretendDrives, "second")).FullName;
            Directory.CreateDirectory(Path.Combine(family, InstalledNames.HomeLibraryFolderName));

            Assert.False(InstalledNames.HomeLibraryExistsIn([empty]));
            Assert.True(InstalledNames.HomeLibraryExistsIn([empty, family]));
        }
        finally
        {
            Directory.Delete(pretendDrives, recursive: true);
        }
    }

    [Fact]
    public void MachineState_SameBeforeAndAfter_HasNoDifferences()
    {
        var state = new MachineState(false, false, 0, true, false, false, false, false);

        Assert.Empty(MachineState.Differences(state, state));
        Assert.Single(MachineState.Differences(state, state with { DataFolderExists = true }));
    }

    [Fact]
    public void ServiceAccountSid_IsMadeLikeWindowsDoesIt()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // TrustedInstaller is the best-known service account: NT SERVICE\TrustedInstaller.
        Assert.Equal("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464", WindowsMachine.ServiceSid("TrustedInstaller").Value);
    }

    [Fact]
    public void InstalledNames_AreTheSameAsInTheInstaller()
    {
        var script = InstallerScript;

        Assert.Contains($"#define ServiceName \"{InstalledNames.ServiceName}\"", script);
        Assert.Contains($"#define ServiceAccount \"{InstalledNames.ServiceAccount}\"", script);
        Assert.Contains($"#define EventSource \"{InstalledNames.EventSource}\"", script);
        Assert.Contains($"#define FirewallRuleName \"{InstalledNames.FirewallRule}\"", script);
        Assert.Contains($"#define ExeName \"{InstalledNames.ExeName}\"", script);
        // "AppId={{GUID}" in the script ({{ is one brace); the "Installed apps" key is "{GUID}_is1".
        var guid = InstalledNames.UninstallKey.Split('{')[1].Split('}')[0];
        Assert.Contains($"AppId={{{{{guid}}}", script);
    }

    [Fact]
    public void ElevatedPart_RunsTheSameToolWithItsOwnCheckAndALogFile()
    {
        var (program, arguments) = WindowsServiceCheck.BuildElevatedCommand(
            @"D:\repo\tool.exe", null, new Uri("http://localhost:5091/"), @"C:\Pictures\4.1", @"C:\Pictures\4.1\part-b.log");

        Assert.Equal("cmd.exe", program);
        Assert.Equal("""/s /c ""D:\repo\tool.exe" --server http://localhost:5091/ --check 4.1-service --out "C:\Pictures\4.1" > "C:\Pictures\4.1\part-b.log" 2>&1" """.TrimEnd(), arguments);
    }

    [Fact]
    public void ElevatedPart_RunByDotnet_PassesTheToolDll()
    {
        var (_, arguments) = WindowsServiceCheck.BuildElevatedCommand(
            @"C:\dotnet\dotnet.exe", @"D:\repo\tool.dll", new Uri("http://localhost:5091/"), @"C:\out", @"C:\out\b.log");

        Assert.StartsWith("""/s /c ""C:\dotnet\dotnet.exe" "D:\repo\tool.dll" --server""", arguments);
    }

    [Fact]
    public void ElevatedPart_IsTheOnlyCheckThatRunsUnderAnotherChecksLock()
    {
        var inside = CheckList.All.Where(check => check.RunsInsideAnotherCheck).Select(check => check.Name).ToList();

        Assert.Equal([InstalledServiceCheck.CheckName], inside);
        Assert.Contains(CheckList.All, check => check.Name == "4.1" && !check.NeedsLogin);
    }

    [Fact]
    public void PartAConfig_HasTheFolderThePortAndThisComputerOnly()
    {
        var json = JsonDocument.Parse(WindowsServiceCheck.BuildPartAConfig(@"D:\x\storage", 5123, 5124)).RootElement;

        Assert.Equal(@"D:\x\storage", json.GetProperty("StorageRoot").GetString());
        Assert.Equal(5123, json.GetProperty("Port").GetInt32());
        Assert.Equal(5124, json.GetProperty("HttpsPort").GetInt32()); // never the default: the family's server may have it
        Assert.False(json.GetProperty("ListenOnNetwork").GetBoolean()); // no firewall question for an exe in artifacts
    }

    [Fact]
    public void ReleaseFiles_FollowTheVersionInDirectoryBuildProps()
    {
        var version = ReleaseFiles.ReadVersion(RepoRoot);

        Assert.Matches(@"^\d+\.\d+\.\d+$", version);
        Assert.EndsWith(Path.Combine("artifacts", "windows", $"PhotoLibrary-Setup-{version}.exe"), ReleaseFiles.Installer(RepoRoot, version));
        Assert.EndsWith(Path.Combine("artifacts", "windows", "server", "PhotoLibrary.Server.exe"), ReleaseFiles.PublishedExe(RepoRoot));
    }

    [Fact]
    public void PhoneAppVersion_IsReadFromTheMobileProject_NotHardCoded()
    {
        // Gate 4.6j: check 3.1 still wanted "0.1" after the app became 0.2 (task 4.6g).
        var version = ReleaseFiles.ReadAppDisplayVersion(RepoRoot);

        Assert.Matches(@"^\d+\.\d+$", version);
        Assert.Contains($"<ApplicationDisplayVersion>{version}</ApplicationDisplayVersion>", File.ReadAllText(Path.Combine(RepoRoot, "src", "PhotoLibrary.Mobile", "PhotoLibrary.Mobile.csproj")), StringComparison.Ordinal);
        Assert.DoesNotContain("\"0.1\"", File.ReadAllText(Path.Combine(RepoRoot, "tools", "PhotoLibrary.VisualChecks", "Checks", "PhoneAppCheck.cs")), StringComparison.Ordinal);
    }

    [Fact]
    public void PartB_UpdatesFromEveryReleaseWithoutHttpsThatMayBeInstalled()
    {
        Assert.Equal(["0.4.1", "0.5.0"], InstalledServiceCheck.UpdatesBeforeHttps.Select(update => update.Version));
        Assert.Equal("B15", InstalledServiceCheck.UpdatesBeforeHttps.Single(update => update.Version == InstalledServiceCheck.VersionBeforeHttps).Step);
    }

    [Fact]
    public void TempFoldersOfCheck41_AreCleanedLikeTheOthers()
    {
        Assert.Contains(StorageCopy.PrefixOfCheck41, StorageCopy.KnownPrefixes);
    }

    [Fact]
    public void TempFoldersOfCheck46_AreCleanedLikeTheOthers()
    {
        Assert.Contains(StorageCopy.PrefixOfCheck46, StorageCopy.KnownPrefixes);
    }
}
