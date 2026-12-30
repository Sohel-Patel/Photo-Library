using System.Text.Json;
using System.Text.RegularExpressions;
using PhotoLibrary.Server.Networking.Announcing;
using PhotoLibrary.Server.WindowsService;

namespace PhotoLibrary.Server.Tests.WindowsService;

/// <summary>
/// The Inno Setup installer script and its build script, read as text (task 4.1c). Running the installer needs
/// Administrator rights, so it is tested for real only by check 4.1 Part B (task 4.1d, with the owner present).
/// </summary>
public sealed class InstallerScriptTests
{
    private static string Iss() => RepoFiles.Read("deploy", "windows", "PhotoLibrary.iss");

    private static string BuildScript() => RepoFiles.Read("deploy", "windows", "build-installer.ps1");

    private static string ProfileScript() => RepoFiles.Read("deploy", "windows", "remove-service-profile.ps1");

    /// <summary>The value of <c>#define Name "value"</c> in the installer script.</summary>
    private static string Define(string name)
    {
        var match = Regex.Match(Iss(), $@"^#define {name} ""([^""]*)""", RegexOptions.Multiline);
        Assert.True(match.Success, $"#define {name} is missing");
        return match.Groups[1].Value;
    }

    /// <summary>The text of one Pascal procedure / function of the [Code] section, up to its closing "end;".</summary>
    private static string CodeBlock(string header)
    {
        var iss = Iss();
        var start = iss.IndexOf(header, StringComparison.Ordinal);
        Assert.True(start >= 0, $"{header} is missing");
        var end = iss.IndexOf("\nend;", start, StringComparison.Ordinal);
        return iss[start..end];
    }

    /// <summary>The lines of one [Section] of the script.</summary>
    private static string[] Section(string name)
    {
        var lines = Iss().Split('\n').Select(line => line.TrimEnd('\r')).ToArray();
        var start = Array.IndexOf(lines, $"[{name}]");
        return start < 0 ? [] : lines.Skip(start + 1).TakeWhile(line => !line.StartsWith('[')).ToArray();
    }

    /// <summary>Every place that runs a Windows tool (the RunTool / RunStep calls) with its argument text.</summary>
    private static string[] ToolCalls() =>
        Regex.Matches(Iss(), @"Run(?:Tool|Step)\((?:Sc|Netsh|Icacls),[^;]*;").Select(match => match.Value).ToArray();

    [Fact]
    public void ServiceName_IsTheSameAsTheServersServiceName()
    {
        Assert.Equal(WindowsServiceSetup.ServiceName, Define("ServiceName"));
    }

    [Fact]
    public void Service_RunsAsTheLimitedVirtualAccount()
    {
        Assert.Equal(@"NT SERVICE\" + WindowsServiceSetup.ServiceName, Define("ServiceAccount"));
        Assert.Contains(@"obj= ""{#ServiceAccount}""", Iss());
        Assert.DoesNotContain("LocalSystem", Iss(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Service_StartsAutomatically_WithADelay_SoAUsbDiskHasTimeToAppear()
    {
        Assert.Contains("start= delayed-auto", Iss());
    }

    [Fact]
    public void Service_ProgramPath_IsInQuotes_BecauseProgramFilesHasASpace()
    {
        Assert.Contains(@"binPath= ""\""' + AppExe + '\""""", Iss());
    }

    [Fact]
    public void Recovery_RestartsAfter5SecondsOnTheFirstFailure_And60SecondsOnLaterOnes()
    {
        Assert.Contains("failure {#ServiceName} reset= 3600 actions= restart/5000/restart/60000/restart/60000", Iss());
    }

    [Fact]
    public void FailureFlag_IsOn_SoTheWizardsExitCode3StartsTheServiceAgain()
    {
        Assert.Contains("failureflag {#ServiceName} 1", Iss());
        Assert.NotEqual(0, WindowsServiceSetup.RestartExitCode);
    }

    [Fact]
    public void EventLogSource_IsRegistered_WithTheNameTheServerWritesTo()
    {
        Assert.Equal(WindowsEventLogWriter.Source, Define("EventSource"));
        var line = Assert.Single(Section("Registry"), l => l.Contains(@"EventLog\Application\{#EventSource}"));
        Assert.Contains("Root: HKLM", line);
        Assert.Contains("EventMessageFile", line);
        Assert.Contains("uninsdeletekey", line); // removed again on uninstall
    }

    [Fact]
    public void FirewallRule_IsForPrivateNetworksOnly()
    {
        var adds = ToolCalls().Where(call => call.Contains("firewall add rule")).ToArray();
        Assert.NotEmpty(adds);
        Assert.All(adds, call => Assert.Contains("profile=private ", call));

        var iss = Iss();
        Assert.DoesNotContain("profile=public", iss, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("profile=domain", iss, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("profile=any", iss, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("private,", iss, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FirewallRule_IsInbound_Tcp_ForThePort_AndOnlyForTheServerProgram()
    {
        var add = Assert.Single(ToolCalls(), call => call.Contains(@"firewall add rule name=""{#FirewallRuleName}"""));
        Assert.Contains("dir=in action=allow protocol=TCP localport=' + ChosenPort", add);
        Assert.Contains(@"program=""' + AppExe + '""", add);
    }

    /// <summary>Task 5.4h: the second port is in the same rule, and only when the server uses it.</summary>
    [Fact]
    public void Installer_OpensBothPorts_InOneRule()
    {
        var add = Assert.Single(ToolCalls(), call => call.Contains("firewall add rule") && call.Contains("protocol=TCP"));
        Assert.Contains("localport=' + ChosenPort + HttpsPortForRule +", add);

        var second = CodeBlock("function HttpsPortForRule");
        Assert.Contains("(ChosenHttpsPort <> '0') and (ChosenHttpsPort <> ChosenPort)", second); // off, or the same port: only one port
        Assert.Contains("Result := ',' + ChosenHttpsPort;", second);
        Assert.Contains("ChosenHttpsPort := DecideHttpsPort;", CodeBlock("procedure CurStepChanged"));

        // The default is the server's own, so the port that the server really uses is the one that is opened.
        using var settings = JsonDocument.Parse(RepoFiles.Read("src", "PhotoLibrary.Server", "appsettings.json"));
        var port = settings.RootElement.GetProperty("HttpsPort").GetInt32();
        Assert.Equal(port.ToString(System.Globalization.CultureInfo.InvariantCulture), Define("DefaultHttpsPort"));
    }

    [Fact]
    public void Installer_StaysOnPrivateNetworks()
    {
        var adds = ToolCalls().Where(call => call.Contains("firewall add rule")).ToArray();
        Assert.Equal(2, adds.Length); // the server's two TCP ports in one rule, and the rule for finding the server
        Assert.All(adds, call => Assert.Contains("profile=private program=\"' + AppExe + '\"", call));
        Assert.DoesNotContain("set rule", Iss(), StringComparison.OrdinalIgnoreCase); // and no rule is widened afterwards
    }

    [Fact]
    public void Installer_NeverChangesAnExistingConfig()
    {
        var iss = Iss();
        Assert.Single(Regex.Matches(iss, "SaveStringToFile|SaveStringsToFile|SetIniString"));
        var write = CodeBlock("procedure WriteConfigIfPortChanged");
        Assert.True(write.IndexOf("if FileExists(ConfigFile) or", StringComparison.Ordinal) is var guard && guard >= 0
            && guard < write.IndexOf("SaveStringToFile(ConfigFile", StringComparison.Ordinal));

        // An update from 0.5.0: no HttpsPort in the file means the default port, which is only opened, not written.
        var decide = CodeBlock("function DecideHttpsPort");
        Assert.Contains("NumberFromConfig('HttpsPort')", decide);
        Assert.Contains("Result := '{#DefaultHttpsPort}';", decide);
    }

    [Fact]
    public void DiscoveryRule_IsUdp5353_FromTheLocalSubnetOnly_AndOnlyForTheServerProgram()
    {
        Assert.Equal("PhotoLibrary discovery", Define("DiscoveryRuleName"));
        var add = Assert.Single(ToolCalls(), call => call.Contains(@"firewall add rule name=""{#DiscoveryRuleName}"""));
        Assert.Contains($"dir=in action=allow protocol=UDP localport={ServerAnnouncement.MdnsPort} remoteip=localsubnet", add);
        Assert.Contains("profile=private ", add);
        Assert.Contains(@"program=""' + AppExe + '""", add);
    }

    [Fact]
    public void DiscoveryRule_IsReplacedByAnUpdate_AndRemovedByTheUninstaller()
    {
        const string delete = @"'advfirewall firewall delete rule name=""{#DiscoveryRuleName}""'";

        var install = CodeBlock("procedure AddFirewallRule");
        var deleteAt = install.IndexOf(delete, StringComparison.Ordinal);
        Assert.True(deleteAt >= 0 && deleteAt < install.IndexOf(@"add rule name=""{#DiscoveryRuleName}""", StringComparison.Ordinal)); // so there is never a second one
        Assert.Contains(delete, CodeBlock("procedure CurUninstallStepChanged"));
    }

    [Fact]
    public void Uninstall_RemovesTheServiceProfile_AfterTheServiceIsDeleted()
    {
        var uninstall = CodeBlock("procedure CurUninstallStepChanged");
        var profileAt = uninstall.IndexOf("RemoveServiceProfile;", StringComparison.Ordinal);
        Assert.True(profileAt > uninstall.IndexOf("'delete {#ServiceName}'", StringComparison.Ordinal));

        Assert.Contains(Section("Files"), line => line.Contains(@"""remove-service-profile.ps1""; DestDir: ""{app}"""));
        Assert.Contains(@"{app}\remove-service-profile.ps1", CodeBlock("procedure RemoveServiceProfile"));
        Assert.Contains("Log(", CodeBlock("procedure RemoveServiceProfile")); // what happened is in the uninstall log
    }

    [Fact]
    public void ProfileScript_TouchesOnlyTheProfileOfOurServiceAccount()
    {
        var script = ProfileScript();

        // The id Windows makes from the service name: SHA-1 of the name in capital letters, as five numbers.
        var hash = System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.Unicode.GetBytes(WindowsServiceSetup.ServiceName.ToUpperInvariant()));
        var sid = "S-1-5-80-" + string.Join("-", Enumerable.Range(0, 5).Select(i => BitConverter.ToUInt32(hash, i * 4)));
        Assert.Contains($"$sid = '{sid}'", script);
        Assert.Contains($"$service = '{WindowsServiceSetup.ServiceName}'", script);
        Assert.Contains(@"$folder = Join-Path $env:SystemRoot ""ServiceProfiles\$service""", script);

        // Everywhere a profile is looked up, the id AND the folder must be the right ones.
        var lookUps = Regex.Matches(script, "Get-CimInstance Win32_UserProfile[^\n]*").Select(match => match.Value).ToArray();
        Assert.Equal(2, lookUps.Length); // now, and at the next restart
        Assert.All(lookUps, line => Assert.Matches(@"-Filter ""SID='\$sid'"" \| Where-Object \{ `?\$_\.LocalPath -eq '?\$folder'? \}", line));
    }

    [Fact]
    public void ProfileScript_NeverDeletesAFolderByHand()
    {
        var script = ProfileScript();

        foreach (var command in new[] { "Remove-Item", "rmdir", "rd ", "del ", "[IO.Directory]", "takeown", "icacls" })
        {
            Assert.DoesNotContain(command, script, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void ProfileThatWaitsForTheRestart_IsForgotten_WhenPhotoLibraryIsInstalledAgain()
    {
        Assert.Contains($"$taskName = '{Define("ProfileTaskName")}'", ProfileScript());
        Assert.Contains("if (-not (Get-Service -Name '$service'", ProfileScript()); // and the task itself looks once more
        var install = CodeBlock("procedure CurStepChanged");
        var deleteAt = install.IndexOf(@"/Delete /F /TN ""{#ProfileTaskName}""", StringComparison.Ordinal);
        Assert.True(deleteAt >= 0 && deleteAt < install.IndexOf("InstallService;", StringComparison.Ordinal));
    }

    [Fact]
    public void DefaultPort_IsThePortOfAppSettings()
    {
        using var settings = JsonDocument.Parse(RepoFiles.Read("src", "PhotoLibrary.Server", "appsettings.json"));
        var port = settings.RootElement.GetProperty("Port").GetInt32();
        Assert.Equal(port.ToString(System.Globalization.CultureInfo.InvariantCulture), Define("DefaultPort"));
    }

    [Fact]
    public void ServiceAccount_GetsModifyRights_OnTheConfigAndStartUpLogFolder()
    {
        Assert.Contains(@"Result := ExpandConstant('{commonappdata}\PhotoLibrary');", Iss());
        Assert.Contains(@"/grant:r ""{#ServiceAccount}:(OI)(CI)M""", CodeBlock("procedure GrantFolderRights"));

        // The installer's folder is the folder of the server's config file and start-up log.
        var config = PhotoLibrary.Core.Configuration.ConfigFileLocator.GetPath(true, @"C:\ProgramData", null);
        Assert.Equal(@"C:\ProgramData\PhotoLibrary\config.json", config);
        Assert.Equal(@"C:\ProgramData\PhotoLibrary\logs", PhotoLibrary.Core.Configuration.ConfigFileLocator.GetStartupLogFolder(true, @"C:\ProgramData"));
    }

    [Fact]
    public void ServiceAccount_GetsOnlyReadRights_OnTheProgramFolder()
    {
        Assert.Contains(@"/grant:r ""{#ServiceAccount}:(OI)(CI)RX""", CodeBlock("procedure GrantFolderRights"));
    }

    [Fact]
    public void Install_SetsUpEverything_AndStartsTheService()
    {
        var install = CodeBlock("procedure CurStepChanged");
        Assert.Contains("ssPostInstall", install);
        foreach (var step in new[] { "InstallService;", "GrantFolderRights;", "AddFirewallRule;", "StartService;" })
        {
            Assert.Contains(step, install);
        }
    }

    [Fact]
    public void ServiceState_IsReadAsANumber_SoItWorksOnEveryWindowsLanguage()
    {
        var iss = Iss();
        Assert.Contains("ServiceStopped = 1;", iss);
        Assert.Contains("ServiceRunning = 4;", iss);

        var state = CodeBlock("function ServiceState");
        Assert.Contains("'query {#ServiceName}'", state);
        Assert.Contains("StrToIntDef(Digits, -1)", state);

        Assert.Contains("WaitForService(ServiceStopped, 60)", iss);
        Assert.Contains("WaitForService(ServiceRunning, 60)", iss);

        // The English state words of "sc query" are never searched for.
        Assert.DoesNotContain("STOPPED", iss, StringComparison.Ordinal);
        Assert.DoesNotContain("RUNNING", iss, StringComparison.Ordinal);
    }

    [Fact]
    public void Upgrade_StopsTheServiceBeforeFilesAreReplaced()
    {
        Assert.Contains("StopServiceAndWait", CodeBlock("function PrepareToInstall"));

        // On an upgrade the service already exists: it is changed, not created a second time.
        var service = CodeBlock("procedure InstallService");
        Assert.Contains("Verb := 'config'", service);
        Assert.Contains("Verb := 'create'", service);
    }

    [Fact]
    public void Upgrade_KeepsThePortOfTheConfigFile_AndNeverRewritesAnExistingConfig()
    {
        Assert.Contains("PortFromConfig", CodeBlock("function DecidePort"));
        Assert.Contains("if FileExists(ConfigFile) or", CodeBlock("procedure WriteConfigIfPortChanged"));
    }

    [Fact]
    public void Uninstall_StopsAndDeletesTheService_TheFirewallRule_AndTheFolderRights()
    {
        var uninstall = CodeBlock("procedure CurUninstallStepChanged");
        Assert.Contains("usUninstall", uninstall);
        Assert.Contains("StopServiceAndWait", uninstall);
        Assert.Contains("'delete {#ServiceName}'", uninstall);
        Assert.Contains(@"'advfirewall firewall delete rule name=""{#FirewallRuleName}""'", uninstall);
        Assert.Contains(@"/remove:g ""{#ServiceAccount}""", uninstall);

        // The folder rights are taken back BEFORE the service is deleted (after that the account name means nothing).
        Assert.True(uninstall.IndexOf("/remove:g", StringComparison.Ordinal) < uninstall.IndexOf("'delete {#ServiceName}'", StringComparison.Ordinal));
    }

    [Fact]
    public void Uninstall_NeverDeletesTheLibraryOrTheConfigFile()
    {
        var iss = Iss();
        Assert.Empty(Section("UninstallDelete"));
        Assert.Empty(Section("UninstallRun"));
        Assert.DoesNotContain("StorageRoot", iss);
        Assert.DoesNotContain("DelTree", iss);
        Assert.DoesNotContain("DeleteFile", iss);
        Assert.DoesNotContain("RemoveDir", iss);

        var programData = Assert.Single(Section("Dirs"), line => line.Contains("{commonappdata}"));
        Assert.Contains("uninsneveruninstall", programData);
    }

    [Fact]
    public void Uninstall_LastPage_SaysThePhotosAndSettingsStay()
    {
        var message = Assert.Single(Section("Messages"), line => line.StartsWith("UninstalledAll="));
        Assert.Contains("NOT deleted", message);
        Assert.Contains("photos", message);
    }

    [Fact]
    public void Installer_Is64Bit_NeedsAdministrator_AndHasTheVersionInItsName()
    {
        var setup = Section("Setup");
        Assert.Contains("PrivilegesRequired=admin", setup);
        Assert.Contains("ArchitecturesInstallIn64BitMode=x64compatible", setup);
        Assert.Contains(@"DefaultDirName={autopf}\{#AppName}", setup);
        Assert.Contains("OutputBaseFilename=PhotoLibrary-Setup-{#AppVersion}", setup);
    }

    [Fact]
    public void Installer_PacksThePublishedServerFolder()
    {
        Assert.Contains(@"#define SourceDir ""..\..\artifacts\windows\server""", Iss());
        Assert.Contains(@"Source: ""{#SourceDir}\*""; DestDir: ""{app}""", Iss());
    }

    [Fact]
    public void BuildScript_TakesTheVersionFromDirectoryBuildProps_AndChecksThePublishedExe()
    {
        var script = BuildScript();
        Assert.Contains("Directory.Build.props", script);
        Assert.Contains("\"/DAppVersion=$version\"", script);
        Assert.Contains("VersionInfo.ProductVersion", script);
    }

    [Fact]
    public void BuildScript_RunsAfterPublish_OrRunsPublishItself()
    {
        var script = BuildScript();
        Assert.Contains(@"artifacts\windows\server", script);
        Assert.Contains("[switch] $Publish", script);
        Assert.Contains("'publish.ps1'", script);
    }

    [Fact]
    public void BuildScript_OnlyBuilds_ItNeverRunsTheInstaller()
    {
        var script = BuildScript();
        Assert.DoesNotContain("Start-Process", script);
        Assert.DoesNotContain("& $setup", script);
        Assert.DoesNotContain("RunAs", script, StringComparison.OrdinalIgnoreCase);
    }
}
