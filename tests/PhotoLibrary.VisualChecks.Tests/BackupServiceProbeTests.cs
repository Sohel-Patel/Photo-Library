using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>Task 3.8c: the readers of check 3.8 parts B and C (what the system says about the app's locks, notification and buttons). Made-up system texts, no phone.</summary>
public sealed class BackupServiceProbeTests
{
    [Fact]
    public void TheStatusLine_IsReadIntoItsParts()
    {
        var view = BackupStatusView.TryParse(
            "phase=Running stage=Uploading item=3/5 file=PL38b-big-1.jpg done=1048576/83886080 sent=5242880 pause=- last=Complete:All photos are backed up. appLocksHeld=True network=Unmetered battery=80 charging=True");

        Assert.NotNull(view);
        Assert.Equal("Running", view.Phase);
        Assert.Equal("Uploading", view.Stage);
        Assert.Equal(3, view.Item);
        Assert.Equal(5, view.Items);
        Assert.Equal(5242880, view.Sent);
        Assert.False(view.IsPaused);
        Assert.Equal("Complete", view.LastKind);
        Assert.Equal("All photos are backed up.", view.LastMessage);
        Assert.True(view.AppLocksHeld);
        Assert.True(view.Charging);
    }

    [Fact]
    public void APausedStatus_SaysWhy_AndNoRunYetIsADash()
    {
        var view = BackupStatusView.TryParse(
            "phase=Running stage=Paused item=1/1 file=a.jpg done=0/10 sent=0 pause=Battery below 15 %. The backup goes on when the phone is charging. last=- appLocksHeld=False network=Metered battery=10 charging=False");

        Assert.NotNull(view);
        Assert.True(view.IsPaused);
        Assert.StartsWith("Battery below 15", view.Pause, StringComparison.Ordinal);
        Assert.Equal("-", view.LastKind);
        Assert.Equal("Metered", view.Network);
    }

    [Fact]
    public void ATextThatIsNotAStatus_IsNotParsed()
    {
        Assert.Null(BackupStatusView.TryParse("blocked ServerOff"));
    }

    [Fact]
    public void TheWakeLock_IsSeenOnlyWhenTheSystemListsIt()
    {
        var held = "Wake Locks: size=1\n  PARTIAL_WAKE_LOCK              'PhotoLibrary:backup' ACQ=-3s123ms (uid=10200 pid=4242)\n";
        var other = "Wake Locks: size=1\n  PARTIAL_WAKE_LOCK              'SomeoneElse' ACQ=-3s (uid=1000 pid=1)\n";

        Assert.True(BackupServiceProbe.WakeLockHeld(held));
        Assert.False(BackupServiceProbe.WakeLockHeld(other));
        Assert.False(BackupServiceProbe.WakeLockHeld("Wake Locks: size=0\n"));
    }

    [Fact]
    public void TheWifiLock_CountsOnlyAmongTheLocksHeldNow_NotTheHistory()
    {
        var held = "Locks acquired: 3 full\nLocks held:\n  WifiLock{PhotoLibrary:backup type=3 uid=10200 workSource=null}\n\nNext section\n";
        var history = "Lock history:\n  WifiLock{PhotoLibrary:backup type=3 uid=10200} acquired then released\n\nLocks held:\n\nNext section\n";

        Assert.True(BackupServiceProbe.WifiLockHeld(held));
        Assert.False(BackupServiceProbe.WifiLockHeld(history));
        Assert.False(BackupServiceProbe.WifiLockHeld("nothing about locks"));
    }

    [Fact]
    public void OurNotification_IsFoundByPackageAndId()
    {
        var dump =
            "\n  NotificationRecord(0x1: pkg=com.other user=UserHandle{0} id=3801 tag=null importance=3)\n    channel=other\n" +
            "\n  NotificationRecord(0x2: pkg=com.suhel.photos user=UserHandle{0} id=3801 tag=null importance=2)\n    channel=backup flags=0x62\n";

        var block = BackupServiceProbe.NotificationBlock(dump, "com.suhel.photos", 3801);

        Assert.NotNull(block);
        Assert.Contains("channel=backup", block, StringComparison.Ordinal);
        Assert.DoesNotContain("com.other", block, StringComparison.Ordinal);
        Assert.Null(BackupServiceProbe.NotificationBlock(dump, "com.suhel.photos", 9));
    }

    [Fact]
    public void ANotificationThatIsGone_IsNotFound_InTheArchiveOfAndroid10()
    {
        var dump =
            "\n    NotificationRecord(0x1: pkg=android user=UserHandle{-1} id=26 tag=null importance=2)\n      icon=x\n" +
            "\n  Archive:\n    StatusBarNotification(pkg=com.suhel.photos user=UserHandle{0} id=3801 tag=null key=0|com.suhel.photos|3801|null|10155)\n";

        Assert.Null(BackupServiceProbe.NotificationBlock(dump, "com.suhel.photos", 3801));
    }

    [Fact]
    public void AButtonInTheShade_IsFoundByItsText_AndTappedInTheMiddle()
    {
        var xml = "<hierarchy><node index=\"0\" text=\"Backing up photos\" bounds=\"[10,100][500,160]\" /><node index=\"1\" text=\"STOP\" bounds=\"[100,300][300,400]\" /></hierarchy>";

        Assert.Equal((200, 350), BackupServiceProbe.CenterOfNode(xml, "Stop"));
        Assert.Null(BackupServiceProbe.CenterOfNode(xml, "Pause"));
    }
}

public sealed class BackupServiceProbeRealDumpTests
{
    [Fact]
    public void TheWifiLock_IsFound_InTheShapeOfARealPhonesDump_NotInTheMulticastPart()
    {
        // The real shape (Oppo, Android 13): a first "Locks held:" with the counters, the real list, then "Multicast Locks held:".
        var dump = "WifiLockManager\nLocks held:\nLocks acquired: 30 full high perf, 0 full low latency\nLocks released: 29 full high perf, 0 full low latency\n\nLocks held:\n    WifiLock{PhotoLibrary:backup type=3 uid=1000 workSource=WorkSource{10372}}\n\nMulticast Locks held:\n";
        var released = dump.Replace("    WifiLock{PhotoLibrary:backup type=3 uid=1000 workSource=WorkSource{10372}}\n", "");

        Assert.True(BackupServiceProbe.WifiLockHeld(dump));
        Assert.False(BackupServiceProbe.WifiLockHeld(released));
    }

    [Fact]
    public void TheServiceType_IsReadFromTheManifestDump()
    {
        var xml = "E: service (line=40)\n  A: http://schemas.android.com/apk/res/android:name(0x01010003)=\"com.suhel.photos.BackupForegroundService\"\n  A: http://schemas.android.com/apk/res/android:foregroundServiceType(0x01010599)=0x00000001\n";

        Assert.Equal(1, BackupServiceProbe.ForegroundServiceType(xml, "BackupForegroundService"));
        Assert.Null(BackupServiceProbe.ForegroundServiceType(xml, "OtherService"));
    }
}
