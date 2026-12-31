using System.Xml.Linq;

namespace PhotoLibrary.Mobile.Tests;

/// <summary>Task 5.3c: the Android side of the automatic backup (it only builds for Android, so its files are read here; check 5.3 runs it).</summary>
public sealed class AutomaticBackupTests
{
    private static readonly XNamespace Android = "http://schemas.android.com/apk/res/android";

    private static string Code(string file) => MobileProjectFiles.Read("Platforms", "Android", "Backup", file);

    private static List<string?> Permissions() =>
        [.. XDocument.Parse(MobileProjectFiles.Read("Platforms", "Android", "AndroidManifest.xml"))
            .Descendants("uses-permission").Select(p => (string?)p.Attribute(Android + "name"))];

    [Fact]
    public void Manifest_HasTheJobAndTheRestartReceiver()
    {
        Assert.Contains("android.permission.RECEIVE_BOOT_COMPLETED", Permissions());
        Assert.Contains("Permission = \"android.permission.BIND_JOB_SERVICE\"", Code("BackupJobService.cs")); // no other app can start it
        var receiver = Code("BackupRestartReceiver.cs");
        Assert.Contains("Exported = false", receiver);
        Assert.Contains("Intent.ActionBootCompleted, Intent.ActionMyPackageReplaced", receiver);
    }

    [Fact]
    public void Manifest_DoesNotAskToIgnoreBatteryOptimisation() =>
        Assert.DoesNotContain("android.permission.REQUEST_IGNORE_BATTERY_OPTIMIZATIONS", Permissions());

    [Fact]
    public void JobNeverStartsTheForegroundService()
    {
        // Android forbids it from the background, and a person did not ask for this run.
        foreach (var code in new[] { Code("BackupJobService.cs"), MobileProjectFiles.Read("BackgroundStart.cs") })
        {
            Assert.DoesNotContain("StartForeground", code);
            Assert.DoesNotContain("controller.Start(", code);
        }

        Assert.Contains("RunAutomaticAsync(RunTime, jobToken)", MobileProjectFiles.Read("BackgroundStart.cs"));
    }

    [Fact]
    public void EveryAppStart_PlansTheJobsAgain()
    {
        var program = MobileProjectFiles.Read("MauiProgram.cs");
        var decided = program.IndexOf("DecideChoiceAtStart()", StringComparison.Ordinal);
        var planned = program.IndexOf("GetRequiredService<AutoBackupSwitch>().Apply();", StringComparison.Ordinal);

        Assert.True(decided > 0 && planned > decided); // an updated phone is "off" before anything is planned
        Assert.Contains("AutoBackupSwitch>()?.Apply()", Code("BackupRestartReceiver.cs"));
    }

    [Fact]
    public void LoginLogoutAndWifiOnly_PlanTheJobsAgain()
    {
        var program = MobileProjectFiles.Read("MauiProgram.cs");

        Assert.Contains("session.LoginStateChanged += () => _ = TellTheSwitchAsync(services, session);", program);
        Assert.Contains("wifiOnlyChanged: services.GetRequiredService<AutoBackupSwitch>().Apply,", program);
        Assert.Contains("fullBackup: services.GetRequiredService<BackupReminder>().AfterFullBackup);", program);
    }

    [Fact]
    public void TheJobs_WaitForTheBatteryAndTheNetwork_AndTheHourlyOneSurvivesARestart()
    {
        var plan = Code("AndroidAutoBackupPlan.cs");

        Assert.Contains("SetRequiresBatteryNotLow(true)", plan);
        Assert.Contains("wifiOnly ? NetworkType.Unmetered : NetworkType.Any", plan);
        Assert.Contains("SetPeriodic(Hour)", plan);
        Assert.Contains("SetPersisted(true)", plan);
        Assert.Contains("if (!IsPlanned(jobs, id, wifiOnly))", plan); // planning a running job again would stop it
    }

    [Fact]
    public void OffTheScreen_NoLoginRenewalByTheClock_AndANewLoginIsOnTheDiskAtOnce()
    {
        Assert.Contains("window.Stopped += (_, _) => _session.PauseTimer();", MobileProjectFiles.Read("App.xaml.cs"));
        Assert.Matches(@"SetAsync\([^;]*;\s+WriteToDiskNow\(\);", MobileProjectFiles.Read("Auth/SecureTokenStore.cs"));
    }

    [Fact]
    public void AJobThatAndroidStops_CancelsTheRun()
    {
        var job = Code("BackupJobService.cs");
        var stop = job[job.IndexOf("public override bool OnStopJob", StringComparison.Ordinal)..];

        Assert.Contains("stop.Cancel();", stop);
        Assert.Contains("KeepAwakeForTheEnd();", stop); // a login renewal that has begun is finished
    }
}
