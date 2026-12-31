using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Tests;

public sealed class RecentTasksTests
{
    private const string Home = "  * Recent #0: Task{51d9fd9 #2 type=home I=com.google.android.apps.nexuslauncher/.NexusLauncherActivity}\n";
    private const string AppInfo =
        "  * Recent #1: Task{2e827d2 #141 type=standard A=1000:com.android.settings}\n"
        + "    mCallingPackage=com.suhel.photos\n    intent={dat=package:com.suhel.photos cmp=com.android.settings/.applications.InstalledAppDetails}\n";

    [Theory]
    [InlineData("  * Recent #1: Task{a1 #5 type=standard A=10295:com.suhel.photos}\n")]
    [InlineData("  * Recent #1: TaskRecord{a1 #5 A=com.suhel.photos U=0 StackId=2 sz=1}\n")]
    [InlineData("  * Recent #1: Task{a1 #5 type=standard I=com.suhel.photos/crc64.MainActivity}\n")]
    public void OurOwnTask_IsFound(string line) => Assert.True(RecentTasks.MayHaveTaskOf(Home + line, "com.suhel.photos"));

    [Fact]
    public void TheAppInfoPageOfOurApp_IsNotOurTask() => Assert.False(RecentTasks.MayHaveTaskOf(Home + AppInfo, "com.suhel.photos"));

    [Fact]
    public void AListThatCannotBeRead_NeverCountsAsSwipedAway() => Assert.True(RecentTasks.MayHaveTaskOf("", "com.suhel.photos"));
}
