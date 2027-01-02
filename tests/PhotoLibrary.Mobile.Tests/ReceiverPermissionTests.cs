using System.Text.RegularExpressions;

namespace PhotoLibrary.Mobile.Tests;

/// <summary>A receiver that other apps can see takes commands from them, unless it asks for a permission they cannot have.</summary>
public partial class ReceiverPermissionTests
{
    [Theory]
    [InlineData("DebugBackup", "DebugBackupReceiver.cs")]
    [InlineData("DebugMedia", "DebugMediaReceiver.cs")]
    public void OnlyAdb_CanSendACommandToADebugReceiver(string folder, string file)
    {
        var declaration = Assert.Single(Receivers().Matches(MobileProjectFiles.Read(folder, file))).Value;

        Assert.Contains("Exported = true", declaration); // adb is not this app, so the receiver must be visible to it
        Assert.Contains("Permission = \"android.permission.DUMP\"", declaration); // held by the shell, never given to an ordinary app
    }

    [GeneratedRegex(@"\[BroadcastReceiver\(.*\)\]")]
    private static partial Regex Receivers();
}
