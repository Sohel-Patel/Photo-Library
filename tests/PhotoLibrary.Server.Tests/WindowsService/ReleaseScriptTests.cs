using System.Diagnostics;

namespace PhotoLibrary.Server.Tests.WindowsService;

/// <summary>The release script <c>deploy/windows/build-release.ps1</c>, read as text (task 4.4b). It only BUILDS and COPIES.</summary>
public sealed class ReleaseScriptTests
{
    // The key's fingerprint as written in the developer guide (section 8) and in the task's brief.
    private const string ReleaseKeyFingerprint =
        "F3:F6:67:70:AA:88:CB:20:23:E9:46:BA:10:EC:4F:F2:57:6B:4B:D9:6F:37:1C:26:79:F8:1B:C5:B2:53:75:01";

    private static string Script() => RepoFiles.Read("deploy", "windows", "build-release.ps1");

    [Fact]
    public void ReleaseScript_RunsPublishAndInstallerScripts_InThatOrder()
    {
        var script = Script();
        var publish = script.IndexOf("publish.ps1')", StringComparison.Ordinal);
        var installer = script.IndexOf("build-installer.ps1')", StringComparison.Ordinal);
        Assert.True(publish > 0, "publish.ps1 is not called");
        Assert.True(installer > publish, "build-installer.ps1 must run after publish.ps1");
    }

    [Fact]
    public void ReleaseScript_RunsCheck46PartA_OnThePublishedExe_AfterPublishAndBeforeTheInstaller()
    {
        var script = Script();
        var publish = script.IndexOf("publish.ps1')", StringComparison.Ordinal);
        var gate = script.IndexOf("--check 4.6", StringComparison.Ordinal);
        var installer = script.IndexOf("build-installer.ps1')", StringComparison.Ordinal);
        Assert.True(gate > publish, "check 4.6 must run after publish.ps1 (on what was just published)");
        Assert.True(gate < installer, "check 4.6 must run before the installer is made");
        Assert.Contains(@"$env:PL_SERVER_EXE = $publishedExe", script);
        Assert.Contains(@"artifacts\windows\server\PhotoLibrary.Server.exe", script);
        Assert.Contains("$env:PL_CHECK_46_PARTS = 'A'", script);
    }

    [Fact]
    public void ReleaseScript_StopsWhenTheGateFails()
    {
        var script = Script();
        Assert.Contains("$gateExitCode = $LASTEXITCODE", script);
        Assert.Contains("if ($gateExitCode -ne 0)", script);
        Assert.Contains("Check 4.6 Part A failed on the published server", script);
    }

    [Fact]
    public void ReleaseScript_PutsTheCheckVariablesBack_AfterTheGate()
    {
        var script = Script();
        Assert.Contains("$env:PL_SERVER_EXE = $savedServerExe", script);
        Assert.Contains("$env:PL_CHECK_46_PARTS = $savedParts", script);
    }

    [Fact]
    public void ReleaseScript_StopsWhenTheDevLoginIsMissing_BeforeAnyBuild()
    {
        var script = Script();
        var devLogin = script.IndexOf("if (-not $env:PL_DEV_USER -or -not $env:PL_DEV_PASSWORD)", StringComparison.Ordinal);
        var firstBuild = script.IndexOf("publish.ps1')", StringComparison.Ordinal);
        Assert.True(devLogin > 0 && devLogin < firstBuild);
    }

    [Fact]
    public void ReleaseScript_BuildsTheSignedApkAsAnApkInReleaseMode()
    {
        var script = Script();
        Assert.Contains("-c Release", script);
        Assert.Contains("-p:AndroidPackageFormat=apk", script);
        Assert.Contains("com.suhel.photos-Signed.apk", script);
    }

    [Fact]
    public void ReleaseScript_DeletesAnOldApkBeforeBuilding_SoAStaleOneIsNeverCopied()
    {
        var script = Script();
        var remove = script.IndexOf("Remove-Item $apk -Force", StringComparison.Ordinal);
        var build = script.IndexOf("dotnet build (Join-Path", StringComparison.Ordinal);
        Assert.True(remove > 0 && build > remove);
    }

    [Fact]
    public void ReleaseScript_StopsWhenTheSigningVariablesAreMissing_BeforeAnyBuild()
    {
        var script = Script();
        var keystore = script.IndexOf("if (-not $env:PL_ANDROID_KEYSTORE)", StringComparison.Ordinal);
        var password = script.IndexOf("if (-not $env:PL_ANDROID_KEYSTORE_PASSWORD)", StringComparison.Ordinal);
        var firstBuild = script.IndexOf("publish.ps1')", StringComparison.Ordinal);
        Assert.True(keystore > 0 && password > 0);
        Assert.True(keystore < firstBuild && password < firstBuild);
        Assert.Contains("PL_ANDROID_KEYSTORE is not set", script);
        Assert.Contains("PL_ANDROID_KEYSTORE_PASSWORD is not set", script);
    }

    [Fact]
    public void ReleaseScript_KnowsTheReleaseKeyFingerprint_AndChecksTheKeyFileAndTheApk()
    {
        var script = Script();
        Assert.Contains(ReleaseKeyFingerprint, script);
        Assert.Contains("NOT the PhotoLibrary release key", script); // the key file, before the build
        Assert.Contains("NOT signed with the PhotoLibrary release key", script); // the APK, after the build
        Assert.Contains("apksigner.bat", script);
        Assert.Contains("--print-certs", script);
    }

    [Fact]
    public void DeveloperGuide_DescribesTheReleaseScript()
    {
        var guide = RepoFiles.Read("docs", "developer-guide.md");
        Assert.Contains("build-release.ps1", guide);
        Assert.Contains("SHA256SUMS.txt", guide);
        Assert.Contains("Get-FileHash", guide);
    }

    [Fact]
    public void ReleaseScript_ChecksTheVersionRules()
    {
        var script = Script();
        Assert.Contains("Directory.Build.props", script);
        Assert.Contains("ApplicationVersion", script);
        Assert.Contains("ApplicationDisplayVersion", script);
        Assert.Contains("git", script); // earlier releases are tags v<version>
        Assert.Contains("needs a HIGHER ApplicationVersion", script);
        Assert.Contains("already exists with version code", script);
    }

    [Fact]
    public void ReleaseScript_ChecksTheApkIsTheRightAppAndVersion()
    {
        var script = Script();
        Assert.Contains("aapt2.exe", script);
        Assert.Contains("com.suhel.photos", script);
        Assert.Contains("version code", script);
    }

    [Fact]
    public void ReleaseScript_CopiesInstallerApkAndReadme_IntoArtifactsReleaseVersion()
    {
        var script = Script();
        Assert.Contains(@"artifacts\release\$version", script);
        Assert.Contains("Copy-Item $installer $Output", script);
        Assert.Contains("Copy-Item $apk $Output", script);
        Assert.Contains("README.md", script);
    }

    [Fact]
    public void ReleaseScript_WritesSha256SumsForEveryFile_ExceptItself()
    {
        var script = Script();
        Assert.Contains("SHA256SUMS.txt", script);
        Assert.Contains("Get-ChildItem $Output -File", script);
        Assert.Contains("-ne 'SHA256SUMS.txt'", script);
        Assert.Contains("-Algorithm SHA256", script);
    }

    [Fact]
    public void ReleaseScript_NeverInstallsAnything_AndNeverRunsTheInstaller()
    {
        var script = Script();
        Assert.DoesNotContain("adb ", script);
        Assert.DoesNotContain("-t:Install", script);
        Assert.DoesNotContain("-t:Run", script);
        Assert.DoesNotContain("Start-Process", script);
        Assert.DoesNotContain("& $installer", script);
        Assert.DoesNotContain("runas", script);
    }

    [Fact]
    public void ReleaseScript_NeverPrintsOrStoresThePassword()
    {
        var script = Script();
        // The password is only handed to keytool through the variable's NAME; the build reads it itself.
        Assert.Contains("'-storepass:env' PL_ANDROID_KEYSTORE_PASSWORD", script);
        foreach (var line in script.Split('\n').Where(l => l.Contains("PL_ANDROID_KEYSTORE_PASSWORD", StringComparison.Ordinal)))
        {
            var code = line.Trim();
            Assert.False(code.StartsWith("Write-", StringComparison.Ordinal), $"prints the password variable: {code}");
        }

        Assert.DoesNotContain("Write-Host $env:", script);
        Assert.DoesNotContain("Read-Host", script);
        Assert.DoesNotContain("-storepass ", script); // a password typed on the command line
        Assert.DoesNotContain("-p:AndroidSigningStorePass", script);
    }

    [Fact]
    public void ReleaseScript_NeverTouchesTheDevLibraryOrTheRealConfig()
    {
        var script = Script();
        Assert.DoesNotContain(".devdata", script);
        Assert.DoesNotContain("ProgramData", script);
    }

    [Fact]
    public void ReleaseScript_WithoutTheSigningVariables_StopsWithAClearMessage()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // the script is for Windows PowerShell
        }

        var script = Path.Combine(RepoFiles.Root(), "deploy", "windows", "build-release.ps1");
        var start = new ProcessStartInfo("powershell.exe")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-ExecutionPolicy");
        start.ArgumentList.Add("Bypass");
        start.ArgumentList.Add("-File");
        start.ArgumentList.Add(script);
        start.ArgumentList.Add("-CheckOnly");
        start.Environment.Remove("PL_ANDROID_KEYSTORE");
        start.Environment.Remove("PL_ANDROID_KEYSTORE_PASSWORD");

        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEnd();
        var output = process.StandardOutput.ReadToEnd();
        Assert.True(process.WaitForExit(60_000), "the script did not end");

        Assert.NotEqual(0, process.ExitCode);
        Assert.Contains("RELEASE STOPPED: PL_ANDROID_KEYSTORE is not set", error + output);
    }
}
