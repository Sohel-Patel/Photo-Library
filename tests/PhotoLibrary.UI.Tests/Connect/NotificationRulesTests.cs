using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>Task 3.8d: what a tap on the backup notification does inside the app (plain C#, no phone).</summary>
public sealed class NotificationRulesTests
{
    [Theory]
    [InlineData("")]
    [InlineData("trash")]
    [InlineData("settings")]
    [InlineData("backup/too-big")]
    [InlineData("backup-setup")]
    [InlineData("/trash/")]
    [InlineData("trash#viewer")]
    public void LoggedIn_OnATabScreen_TheTapOpensTheBackupTab(string path)
    {
        Assert.True(NotificationRules.ShouldOpenBackup(path, loggedIn: true));
    }

    [Theory]
    [InlineData("login")]
    [InlineData("connect")]
    [InlineData("pair")]
    [InlineData("pair?code=1")]
    public void OnTheConnectOrLoginScreens_TheTapChangesNothing(string path)
    {
        Assert.False(NotificationRules.ShouldOpenBackup(path, loggedIn: true));
    }

    [Theory]
    [InlineData("")]
    [InlineData("trash")]
    public void NotLoggedIn_TheTapNeverShowsTheBackupTab(string path)
    {
        Assert.False(NotificationRules.ShouldOpenBackup(path, loggedIn: false));
    }

    [Fact]
    public void AlreadyOnTheBackupTab_TheTapChangesNothing()
    {
        Assert.False(NotificationRules.ShouldOpenBackup("backup", loggedIn: true));
        Assert.False(NotificationRules.ShouldOpenBackup("/backup/", loggedIn: true));
    }

    [Fact]
    public void TheNotificationAndTheActivity_UseTheSameWords()
    {
        Assert.Equal("backup", NotificationRules.OpenBackupValue);
        Assert.Equal("backup", NotificationRules.BackupPage);
    }
}
