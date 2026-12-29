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
        Assert.Contains("service.StartForeground(id, notifications.BuildRunning(notice), ForegroundService.TypeDataSync)", code);
        Assert.Contains("flow.Started(first);", code); // at once, before anything slow
    }

    [Fact]
    public void TheService_EndsThroughTheNotificationFlow_AndAlwaysStops()
    {
        // The owner's hand test (2026-12-29): the progress notification with its Stop button stayed after "Backup finished". The order of the calls
        // is in BackupNotificationFlow (plain C#, tested in Backup.Tests); the service must use it for every redraw and for the end.
        var code = Code("BackupForegroundService.cs");

        Assert.Contains("_flow?.Ended(BackupNotice.ForEnd(result));", code);
        Assert.Contains("flow.Progress(BackupNotice.ForRun(controller.Status))", code);
        Assert.DoesNotContain("_notifications.Show(", code); // nothing posts past the flow
        Assert.DoesNotContain("StopForegroundFlags.Detach);\n        _notifications", code);
        var end = code[code.IndexOf("_flow?.Ended(", StringComparison.Ordinal)..];
        Assert.Contains("finally", end[..end.IndexOf("StopSelf()", StringComparison.Ordinal)]); // StopSelf also when the notification fails
        var flow = File.ReadAllText(Path.Combine(MobileProjectFiles.Folder, "..", "PhotoLibrary.Backup", "App", "BackupNotificationFlow.cs"));
        Assert.Contains("public const int RunningId = 3801;", flow); // the checks read these ids
        Assert.Contains("public const int EndedId = 3802;", flow);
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
    public void TheBackupEngine_GetsAnUploadClient_WithNoOverallTimeLimit()
    {
        // Gate 3.9c: .NET's default 100 s per request cut every 8 MB piece on a link slower than about 0.7 Mbit/s. The engine's own limits decide.
        var program = MobileProjectFiles.Read("MauiProgram.cs").ReplaceLineEndings("\n");

        var upload = program[program.IndexOf("private static HttpClient NewUploadClient(", StringComparison.Ordinal)..];
        upload = upload[..upload.IndexOf("\n    }\n", StringComparison.Ordinal)];
        Assert.Contains("var client = NewPageClient(services);", upload); // the same guarded chain (address, home network, identity, token)
        Assert.Contains("client.Timeout = Timeout.InfiniteTimeSpan;", upload);

        var at = program.IndexOf("return new BackupController(", StringComparison.Ordinal);
        var controller = program.Substring(at - 600, 600);
        Assert.Contains("var http = NewUploadClient(services);", controller);
        Assert.DoesNotContain("var http = NewPageClient(services);", program); // the engine never gets the 100 s client again
        Assert.Contains("DebugEngineHost(", program);
        Assert.Contains("services.GetRequiredService<ApiClient>(), NewUploadClient(services)));", program); // the Debug engine page (check 3.7) too
    }

    [Fact]
    public void TheDebugCommand_ClearNotifications_ClearsOnlyTheAppsOwn_AndNeverWhileABackupRuns()
    {
        // Gate 3.9c: check 3.8 step B3 clears the app's old notifications first, so the new backup notification and its Stop are near the top.
        var host = MobileProjectFiles.Read("DebugBackup", "DebugBackupHost.cs").ReplaceLineEndings("\n");

        Assert.Contains("case \"clear-notifications\":\n                return ClearNotifications();", host);
        var method = host[host.IndexOf("private string ClearNotifications()", StringComparison.Ordinal)..];
        method = method[..method.IndexOf("\n    }\n", StringComparison.Ordinal)];
        Assert.True(
            method.IndexOf("controller.Status.IsBusy", StringComparison.Ordinal) < method.IndexOf("CancelAll()", StringComparison.Ordinal),
            "a running backup is asked about BEFORE anything is cleared");
        Assert.Contains("return \"busy: nothing cleared\";", method);
        Assert.Contains("manager.CancelAll();", method); // NotificationManager.CancelAll: only the notifications of this app
    }

    [Fact]
    public void TheDebugBackupHost_IsNamedOnlyInsideDebugBlocks()
    {
        var program = MobileProjectFiles.Read("MauiProgram.cs");

        Assert.Contains("DebugBackup.DebugBackupHost", program);
        Assert.DoesNotContain("DebugBackup", DebugBlocks.WithoutDebugCode(program));
    }
}
