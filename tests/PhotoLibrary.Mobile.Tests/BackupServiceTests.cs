using System.Xml.Linq;

namespace PhotoLibrary.Mobile.Tests;

/// <summary>
/// Task 3.8c: the Android side of the backup run (foreground service, locks, notification, watchers). They read the project files as
/// text; the real behaviour is checked on a real phone and on the emulator by check 3.8 parts B and C.
/// </summary>
public sealed class BackupServiceTests
{
    private static readonly XNamespace Android = "http://schemas.android.com/apk/res/android";

    private static List<string?> ManifestPermissions() =>
        XDocument.Parse(MobileProjectFiles.Read("Platforms", "Android", "AndroidManifest.xml"))
            .Descendants("uses-permission").Select(p => (string?)p.Attribute(Android + "name")).ToList();

    private static string Code(string file) => MobileProjectFiles.Read("Platforms", "Android", "Backup", file);

    [Theory]
    [InlineData("FOREGROUND_SERVICE")]
    [InlineData("FOREGROUND_SERVICE_DATA_SYNC")]
    [InlineData("WAKE_LOCK")]
    public void TheManifest_DeclaresWhatTheServiceAndTheLocksNeed(string name)
    {
        Assert.Contains($"android.permission.{name}", ManifestPermissions());
    }

    [Fact]
    public void TheApp_NeverAsksToBeTakenOffTheBatteryList()
    {
        // Owner answer 3: the help card only OPENS Android's battery pages. No permission for it, and no code that asks.
        Assert.DoesNotContain("android.permission.REQUEST_IGNORE_BATTERY_OPTIMIZATIONS", ManifestPermissions());

        var allCode = string.Concat(Directory.EnumerateFiles(MobileProjectFiles.Folder, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Select(File.ReadAllText));
        Assert.DoesNotContain("ActionRequestIgnoreBatteryOptimizations", allCode);
    }

    [Fact]
    public void TheService_IsADataSyncForegroundService_NotExported_AndNotSticky()
    {
        var code = Code("BackupForegroundService.cs");

        Assert.Contains("ForegroundServiceType = ForegroundService.TypeDataSync", code);
        Assert.Contains("Exported = false", code);
        Assert.Contains("StartCommandResult.NotSticky", code);
        Assert.DoesNotContain("StartCommandResult.Sticky", code.Replace("NotSticky", ""));
        Assert.DoesNotContain("RedeliverIntent", code);
        Assert.Contains("StartForeground(BackupNotifications.NotificationId, _notifications.BuildRunning(first), ForegroundService.TypeDataSync)", code);
    }

    [Fact]
    public void TheService_StopsCleanlyWhenAndroidsSixHourLimitIsReached()
    {
        var code = Code("BackupForegroundService.cs");

        Assert.Contains("public override void OnTimeout(int startId, ForegroundService fgsType)", code);
        Assert.Contains("controller?.Stop(StopReason.AndroidTimeLimit)", code);
        Assert.Contains("StopSelf()", code); // Android wants the service to end within a few seconds
    }

    [Fact]
    public void TheNotificationStopButton_StopsTheRunLikeTheAppsButton()
    {
        var service = Code("BackupForegroundService.cs");
        var notes = Code("BackupNotifications.cs");

        Assert.Contains("intent?.Action == ActionStop", service);
        Assert.Contains("controller?.Stop(StopReason.Person)", service);
        Assert.Contains("BackupTexts.NotificationStop", notes);
        Assert.Contains("BackupForegroundService.ActionStop", notes);
        Assert.Contains("PendingIntentFlags.Immutable", notes); // nobody can change what the button does
    }

    [Fact]
    public void TheNotification_IsQuiet_HasALockScreenVersion_AndAProgressBar()
    {
        var notes = Code("BackupNotifications.cs");

        Assert.Contains("NotificationImportance.Low", notes);
        Assert.Contains("SetPublicVersion(", notes);
        Assert.Contains("notice.Public", notes); // the words of the lock screen come from the plain-C# rule (no names, counts, sizes)
        Assert.Contains("VisibilityPrivate", notes);
        Assert.Contains("SetProgress(", notes);
    }

    [Fact]
    public void TheLocks_AreAPartialWakeLockAndAWifiLock_WithOneTag_AndNeverThrow()
    {
        var code = Code("AndroidBackupLocks.cs");

        Assert.Contains("WakeLockFlags.Partial", code);
        Assert.Contains("CreateWifiLock(", code);
        Assert.Contains("SetReferenceCounted(false)", code);
        Assert.Contains("\"PhotoLibrary:backup\"", code);
        Assert.Contains("_wake.Release()", code);
        Assert.Contains("_wifi.Release()", code);
        Assert.DoesNotContain("throw ", code);
    }

    [Fact]
    public void TheWatchers_ListenToTheNetworkAndTheBattery_AndUseTheSharedRules()
    {
        var code = Code("AndroidDeviceConditions.cs");

        Assert.Contains("RegisterDefaultNetworkCallback", code);
        Assert.Contains("NetCapability.NotMetered", code);
        Assert.Contains("Intent.ActionBatteryChanged", code);
        Assert.Contains("DeviceConditionRules.NetworkFrom", code);
        Assert.Contains("DeviceConditionRules.BatteryPercentFrom", code);
        Assert.Contains("DeviceConditionRules.IsCharging", code);
    }

    [Fact]
    public void TheBatteryHelp_UsesTheSharedLinkOrder_AndOnlyOpensPages()
    {
        var code = Code("BackupSmallParts.cs");

        Assert.Contains("BatteryHelpLinks.Order", code);
        Assert.Contains("Settings.ActionApplicationDetailsSettings", code);
        Assert.Contains("Settings.ActionIgnoreBatteryOptimizationSettings", code); // the LIST of apps, not the "allow this app" question
    }

    [Fact]
    public void TheController_IsBuiltWithTheRealParts_InMauiProgram()
    {
        var program = MobileProjectFiles.Read("MauiProgram.cs");

        foreach (var name in new[] { "AndroidDeviceConditions", "AndroidBackupLocks", "IBackupHost, AndroidBackupHost", "IBackupSettings, PreferencesBackupSettings", "ServerOnlineFromWatch", "AppBackupAccount", "new BackupController(" })
        {
            Assert.Contains(name, program);
        }
    }

    [Theory]
    [InlineData("DebugBackupHost.cs")]
    [InlineData("DebugBackupReceiver.cs")]
    public void TheDebugBackupFile_IsOneWholeFileInsideDebugOnly(string file)
    {
        var lines = MobileProjectFiles.Read("DebugBackup", file).Replace("\r", "").Split('\n')
            .Select(l => l.TrimEnd()).Where(l => l.Length > 0).ToList();

        Assert.Equal("#if DEBUG", lines[0]);
        Assert.Equal("#endif", lines[^1]);
        Assert.Single(lines, l => l.StartsWith("#if", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.StartsWith("#else", StringComparison.Ordinal) || l.StartsWith("#elif", StringComparison.Ordinal));
    }

    [Fact]
    public void TheDebugBackupHost_IsNamedOnlyInsideDebugBlocks()
    {
        var program = MobileProjectFiles.Read("MauiProgram.cs");

        Assert.Contains("DebugBackup.DebugBackupHost", program);
        Assert.DoesNotContain("DebugBackup", DebugBlocks.WithoutDebugCode(program));
    }
}
