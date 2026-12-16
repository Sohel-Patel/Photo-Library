using PhotoLibrary.VisualChecks.Checks;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>
/// Gate 3.9c, check 3.8 step B3 on the emulator (owner's decisions): the backup was already complete when the check reached the Stop button in the
/// notification shade (the upload stayed at 1 MB/s on the emulator, and 64 old "Download complete" notices filled the shade). Now the link is slowed
/// to 100 KB/s on every device while the check looks for Stop, and the old notifications leave the shade before B3. No limit changed.
/// </summary>
public sealed class StopSearchTests
{
    // Real lines of "dumpsys notification --noredact" on the Android 16 emulator (gate 3.9c), plus one of the app's own.
    private const string Dumpsys = """
          Notification List:
            NotificationRecord(0x04866c6a: pkg=com.android.providers.downloads user=UserHandle{0} id=0 tag=0|com.android.providers.downloads|g:Aggregate_AlertingSection importance=3 key=0|com.android.providers.downloads|0|0|com.android.providers.downloads|g:Aggregate_AlertingSection|10105|0|com.android.providers.downloads|g:Aggregate_AlertingSection: Notification(channel=null shortcut=null)
              uid=10105 userId=0
            NotificationRecord(0x0b4a51f8: pkg=com.android.providers.downloads user=UserHandle{0} id=0 tag=3:94 importance=3 key=0|com.android.providers.downloads|0|3:94|10105: Notification(channel=complete shortcut=null contentView=null)
              uid=10105 userId=0
            NotificationRecord(0x00ce95a4: pkg=com.android.providers.downloads user=UserHandle{0} id=0 tag=3:93 importance=3 key=0|com.android.providers.downloads|0|3:93|10105: Notification(channel=complete shortcut=null contentView=null)
            NotificationRecord(0x0c000001: pkg=com.suhel.photos user=UserHandle{0} id=3801 tag=null importance=2 key=0|com.suhel.photos|3801|null|10230: Notification(channel=backup shortcut=null)
        """;

    [Fact]
    public void DownloadNoticeKeys_AreReadFromDumpsys_WithTheGroupKey()
    {
        var keys = BackupServiceProbe.NotificationKeys(Dumpsys, BackupServiceProbe.DownloadsPackage);

        Assert.Equal(
            [
                "0|com.android.providers.downloads|0|0|com.android.providers.downloads|g:Aggregate_AlertingSection|10105|0|com.android.providers.downloads|g:Aggregate_AlertingSection",
                "0|com.android.providers.downloads|0|3:94|10105",
                "0|com.android.providers.downloads|0|3:93|10105",
            ],
            keys);
    }

    [Fact]
    public void OnlyThePackageAskedFor_IsListed_TheAppsBackupNotificationIsNotSnoozed()
    {
        var downloads = BackupServiceProbe.NotificationKeys(Dumpsys, BackupServiceProbe.DownloadsPackage);
        var app = BackupServiceProbe.NotificationKeys(Dumpsys, "com.suhel.photos");

        Assert.DoesNotContain(downloads, key => key.Contains("com.suhel.photos", StringComparison.Ordinal));
        Assert.Equal(["0|com.suhel.photos|3801|null|10230"], app);
    }

    [Fact]
    public void NoNotifications_GivesNoKeys()
    {
        Assert.Empty(BackupServiceProbe.NotificationKeys("  Notification List:\n", BackupServiceProbe.DownloadsPackage));
    }

    [Fact]
    public void SnoozeCommand_HidesForAnHour_AndQuotesTheKey()
    {
        Assert.Equal(
            "cmd notification snooze --for 3600000 '0|com.android.providers.downloads|0|3:94|10105'",
            BackupServiceProbe.SnoozeCommand("0|com.android.providers.downloads|0|3:94|10105", PhoneBackupAccessCheck.NoticeSnoozeMilliseconds));
        Assert.DoesNotContain("x'; rm", BackupServiceProbe.SnoozeCommand("x'; rm -rf /", 1000)); // a quote in a key cannot end the quoting
    }

    [Fact]
    public void WhileLookingForStop_TheRestOfTheBigFile_TakesMinutes()
    {
        // The emulator's test file is 60 MB; B3 waits until 12 MB are sent, then slows the link. The shade search of the failed run took about 4 minutes
        // (2 rounds of 12 scrolls with a screenshot each); the rest of the file must take clearly longer than that.
        const double restBytes = (60 - 12) * 1024.0 * 1024;
        var seconds = restBytes / PhoneBackupAccessCheck.StopSearchBytesPerSecond;

        Assert.Equal(100_000, PhoneBackupAccessCheck.StopSearchBytesPerSecond);
        Assert.True(seconds > 8 * 60, $"{seconds:0} s");
    }

    [Fact]
    public void StepB3_SlowsTheLinkOnEveryDevice_AndClearsOldNotificationsBeforeItStarts()
    {
        var steps = File.ReadAllText(Path.Combine(RepoRoot(), "tools", "PhotoLibrary.VisualChecks", "Checks", "PhoneBackupServiceCheck.Steps.cs"));
        var b3 = steps[steps.IndexOf("private async Task StepB3StopFromTheNotificationAsync()", StringComparison.Ordinal)..];
        b3 = b3[..b3.IndexOf("TapNotificationButtonAsync(\"Stop\")", StringComparison.Ordinal)];

        Assert.Contains("_proxy.MaxBytesPerSecondToServer = StopSearchBytesPerSecond;", b3);
        Assert.DoesNotContain("if (!_isEmulator)", b3); // before gate 3.9c only real phones were slowed
        Assert.True(
            b3.IndexOf("await ClearOldNotificationsAsync();", StringComparison.Ordinal) < b3.IndexOf("StartBackupAsync(\"B3\")", StringComparison.Ordinal),
            "the old notifications must leave the shade before the backup starts");
        Assert.Contains("BackupCommandAsync(\"clear-notifications\")", steps);
        Assert.Contains("if (!_isEmulator)\n        {\n            return;\n        }", steps.ReplaceLineEndings("\n")); // download notices: only on an emulator
    }

    private static string RepoRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "PhotoLibrary.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new InvalidOperationException("PhotoLibrary.slnx not found");
    }
}
