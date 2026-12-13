namespace PhotoLibrary.Mobile.Tests;

/// <summary>
/// Task 3.5d: Google's code scanner, the "Scan QR code" button, and the Debug-only scan file. The app's files are read as text
/// (no phone, no MAUI). The REAL Release build is checked by check 3.5 (it reads the compiled assemblies).
/// </summary>
public class QrScannerTests
{
    private const string DebugFile = "DebugScanFile.cs";

    // ---------- The Connect screen ----------

    [Fact]
    public void ConnectScreen_HasAScanQrCodeButton_AboveTheAddressBox()
    {
        var page = MobileProjectFiles.Read("Components", "Pages", "Connect.razor");

        Assert.Contains("data-testid=\"scan-button\"", page);
        Assert.Contains("Scan QR code", page);
        Assert.True(page.IndexOf("scan-button", StringComparison.Ordinal) < page.IndexOf("server-address", StringComparison.Ordinal),
            "The scan button must come before the address box.");
        Assert.Contains("Or type the address", page);
    }

    [Fact]
    public void ConnectScreen_ScansThroughTheScannerInterface_AndPairsThroughThePairingRules()
    {
        var page = MobileProjectFiles.Read("Components", "Pages", "Connect.razor");

        Assert.Contains("@inject IQrScanner Scanner", page);
        Assert.Contains("@inject PhonePairing Pairing", page);
        Assert.Contains("Scanner.ScanAsync", page);
        Assert.Contains("Pairing.PairAsync(", page);
    }

    [Fact]
    public void ConnectScreen_CancelledScan_IsAQuietNote_NotAnError()
    {
        var page = MobileProjectFiles.Read("Components", "Pages", "Connect.razor");

        Assert.Contains("Scan cancelled", page);
        Assert.Contains("data-testid=\"scan-note\"", page);
    }

    [Fact]
    public void ConnectScreen_AsksBeforeReplacingALogin_AndTheQrTextIsNeverStoredOrLogged()
    {
        var page = MobileProjectFiles.Read("Components", "Pages", "Connect.razor");

        Assert.Contains("PairingOutcome.NeedsConfirmation", page);
        Assert.Contains("PairingTexts.SameServerQuestion", page);
        Assert.DoesNotContain("Preferences", page);
        Assert.DoesNotContain("SecureStorage", page);
        Assert.DoesNotContain("Console.", page);
        Assert.DoesNotContain("Logger", page);
    }

    [Fact]
    public void LoginScreen_ShowsTheMessageOfARefusedCode()
    {
        var login = MobileProjectFiles.Read("Components", "Pages", "Login.razor");

        Assert.Contains("data-testid=\"login-notice\"", login);
        Assert.Contains("Notice.Text", login);
    }

    // ---------- Google's scanner ----------

    [Fact]
    public void TheProject_UsesGooglesCodeScanner()
    {
        var project = MobileProjectFiles.Read("PhotoLibrary.Mobile.csproj");

        Assert.Contains("Xamarin.GooglePlayServices.Code.Scanner", project);
    }

    [Fact]
    public void TheScanner_ReadsOnlyQrCodes_AndAsksForTheModuleAtInstall()
    {
        var scanner = MobileProjectFiles.Read("Connect", "GoogleQrScanner.cs");

        Assert.Contains("Barcode.FormatQrCode", scanner);
        Assert.Contains("GmsBarcodeScanning.GetClient", scanner);
        Assert.Contains("com.google.mlkit.vision.DEPENDENCIES", scanner);
        Assert.Contains("barcode_ui", scanner);
    }

    [Fact]
    public void TheScanner_ChecksTheModuleBeforeScanning_AndInstallsItWithProgress()
    {
        // Task 3.8e: after a Play services update the scanner module was gone on the Oppo and the scan failed.
        var scanner = MobileProjectFiles.Read("Connect", "GoogleQrScanner.cs");
        var module = MobileProjectFiles.Read("Connect", "GoogleScannerModule.cs");
        var page = MobileProjectFiles.Read("Components", "Pages", "Connect.razor");

        Assert.Contains("ScannerPreparation", scanner);
        Assert.True(scanner.IndexOf("PrepareAsync", StringComparison.Ordinal) < scanner.IndexOf("StartScan", StringComparison.Ordinal),
            "the module must be checked before the scanner is started");
        Assert.Contains("AreModulesAvailable", module);
        Assert.Contains("InstallModules", module);
        Assert.Contains("OnInstallStatusUpdated", module);
        Assert.DoesNotContain(".AsAsync", module);
        Assert.Contains("scan-progress", page);
    }

    [Fact]
    public void TheScanner_HandlesBackAsACancel_WithItsOwnListener_NotTheAsAsyncHelper()
    {
        // Found on the Oppo in task 3.5e: Back in Google's scanner closed the whole app, because the library helper AsAsync
        // calls SetException(null) when the task is cancelled, and that throws inside Android's callback.
        var scanner = MobileProjectFiles.Read("Connect", "GoogleQrScanner.cs");
        var code = string.Join('\n', scanner.Split('\n').Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));

        Assert.DoesNotContain(".AsAsync", code);
        Assert.Contains("IOnCanceledListener", scanner);
        Assert.Contains("AddOnCanceledListener", scanner);
        Assert.Contains("TrySetCanceled", scanner);
        Assert.Contains("ScanResult.Cancelled()", scanner);
    }

    [Fact]
    public void TheScanner_IsRegistered_AndPairingRulesAreRegistered()
    {
        var program = MobileProjectFiles.Read("MauiProgram.cs");

        Assert.Contains("IQrScanner, GoogleQrScanner", program);
        Assert.Contains("services.AddSingleton<PhonePairing>()", program);
    }

    [Fact]
    public void TheManifest_AsksForNoCameraPermission()
    {
        // Google's scanner has its own screen and its own camera access: our app never sees the camera picture.
        var manifest = MobileProjectFiles.Read("Platforms", "Android", "AndroidManifest.xml");

        Assert.DoesNotContain("android.permission.CAMERA", manifest, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("android.hardware.camera", manifest, StringComparison.OrdinalIgnoreCase);
    }

    // ---------- The Debug-only scan file (decision Q6) ----------

    [Fact]
    public void TheDebugScanFile_IsOneWholeFileInsideDebugOnly()
    {
        var lines = MobileProjectFiles.Read("Connect", DebugFile).Replace("\r", "").Split('\n')
            .Select(l => l.TrimEnd()).Where(l => l.Length > 0).ToList();

        Assert.Equal("#if DEBUG", lines[0]);
        Assert.Equal("#endif", lines[^1]);
        // Exactly one #if and one #endif: nothing in the middle can switch it back on.
        Assert.Single(lines, l => l.StartsWith("#if", StringComparison.Ordinal));
        Assert.Single(lines, l => l.StartsWith("#endif", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.StartsWith("#else", StringComparison.Ordinal) || l.StartsWith("#elif", StringComparison.Ordinal));
    }

    [Fact]
    public void NoOtherFileOfTheApp_NamesTheDebugScanFile_OutsideADebugBlock()
    {
        var offenders = new List<string>();
        foreach (var file in AppSourceFiles().Where(f => !f.EndsWith(DebugFile, StringComparison.Ordinal)))
        {
            var outsideDebug = DebugBlocks.WithoutDebugCode(File.ReadAllText(file));
            if (outsideDebug.Contains("DebugScanFile", StringComparison.Ordinal) ||
                outsideDebug.Contains("pairing-scan", StringComparison.Ordinal))
            {
                offenders.Add(Path.GetRelativePath(MobileProjectFiles.Folder, file));
            }
        }

        Assert.True(offenders.Count == 0, "These files name the Debug scan file outside #if DEBUG: " + string.Join(", ", offenders));
    }

    [Fact]
    public void TheDebugScanFile_IsUsedOnlyInsideDebugInMauiProgram()
    {
        var program = MobileProjectFiles.Read("MauiProgram.cs");

        Assert.Contains("new DebugScanFile(", program); // it IS used in Debug...
        Assert.DoesNotContain("DebugScanFile", DebugBlocks.WithoutDebugCode(program)); // ...and only there
    }

    [Fact]
    public void TheDebugScanFile_TakesTheFileFromTheAppsPrivateFolder_AndUsesItOnce()
    {
        var file = MobileProjectFiles.Read("Connect", DebugFile);

        Assert.Contains("pairing-scan.txt", file);
        Assert.Contains("File.Delete(path)", file);
        Assert.Contains("FileSystem.AppDataDirectory", MobileProjectFiles.Read("MauiProgram.cs"));
    }

    // ---------- The helper that hides Debug code (it must be right, or the test above proves nothing) ----------

    [Fact]
    public void DebugBlocks_RemovesTheDebugPart_AndKeepsTheElsePart()
    {
        const string code = "a\n#if DEBUG\nsecret\n#else\nrelease\n#endif\nz\n";

        var left = DebugBlocks.WithoutDebugCode(code);

        Assert.DoesNotContain("secret", left);
        Assert.Contains("release", left);
        Assert.Contains("a", left);
        Assert.Contains("z", left);
    }

    [Fact]
    public void DebugBlocks_HandlesBlocksInsideOtherBlocks()
    {
        const string code = "#if ANDROID\nx\n#if DEBUG\nsecret\n#endif\ny\n#endif\n";

        var left = DebugBlocks.WithoutDebugCode(code);

        Assert.DoesNotContain("secret", left);
        Assert.Contains("x", left);
        Assert.Contains("y", left);
    }

    [Fact]
    public void DebugBlocks_DoesNotTreatANotDebugBlockAsDebug()
    {
        const string code = "#if !DEBUG\nrelease\n#else\nsecret\n#endif\n";

        var left = DebugBlocks.WithoutDebugCode(code);

        // "#if !DEBUG" is not a Debug block, so its text is not hidden (a name there would be found and fail the test).
        Assert.Contains("release", left);
        Assert.Contains("secret", left);
    }

    private static IEnumerable<string> AppSourceFiles() =>
        Directory.EnumerateFiles(MobileProjectFiles.Folder, "*.*", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => Path.GetExtension(f) is ".cs" or ".razor" or ".xml" or ".xaml" or ".csproj" or ".json" or ".html" or ".css" or ".js" or ".props" or ".targets" or ".txt");
}

/// <summary>Removes the code that only a Debug build compiles (<c>#if DEBUG</c> up to its <c>#else</c> or <c>#endif</c>).</summary>
internal static class DebugBlocks
{
    public static string WithoutDebugCode(string source)
    {
        // One entry per open #if: is the line we are in compiled only in Debug?
        var open = new Stack<(bool IsDebugIf, bool InElse)>();
        var kept = new List<string>();

        foreach (var line in source.Replace("\r", "").Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("#if", StringComparison.Ordinal))
            {
                open.Push((trimmed is "#if DEBUG", false));
                continue;
            }

            if (trimmed.StartsWith("#else", StringComparison.Ordinal) && open.Count > 0)
            {
                var top = open.Pop();
                open.Push((top.IsDebugIf, true));
                continue;
            }

            if (trimmed.StartsWith("#endif", StringComparison.Ordinal) && open.Count > 0)
            {
                open.Pop();
                continue;
            }

            // Debug-only when any open block is "#if DEBUG" and we are still in its first part.
            if (!open.Any(b => b.IsDebugIf && !b.InElse))
            {
                kept.Add(line);
            }
        }

        return string.Join('\n', kept);
    }
}
