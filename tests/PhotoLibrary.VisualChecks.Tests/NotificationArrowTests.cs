using PhotoLibrary.VisualChecks.Checks;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>
/// Gate 3.9c, check 3.8 step B3 on the Android 16 emulator: our notification was in the shade but FOLDED in the "Silent" section, and its Stop
/// button only shows after its small arrow is tapped. The check tapped a fixed spot "92 px above the title" (another phone's layout), hit empty
/// space and closed the shade. Now it finds the arrow in the uiautomator dump. Also: B7 and 3.R expect the new, honest headline.
/// </summary>
public sealed class NotificationArrowTests
{
    // Real nodes of a uiautomator dump of the Android 16 emulator's shade (gate 3.9c), plus our folded card laid out the same way.
    private const string Shade = """
        <hierarchy rotation="0">
        <node index="0" text="" resource-id="com.android.systemui:id/expandableNotificationRow" class="android.widget.FrameLayout" content-desc="" bounds="[42,1091][1038,1309]">
          <node index="0" text="" resource-id="android:id/alternate_expand_target" class="android.view.View" content-desc="" bounds="[42,1091][179,1309]" />
          <node index="1" text="" resource-id="android:id/notification_headerless_view_row" class="android.widget.LinearLayout" content-desc="" bounds="[179,1091][1038,1309]">
            <node index="0" text="Set a screen lock" resource-id="android:id/title" class="android.widget.TextView" content-desc="" bounds="[179,1143][459,1194]" />
            <node index="1" text="" resource-id="android:id/expand_button_touch_container" class="android.widget.FrameLayout" content-desc="" bounds="[891,1091][1038,1309]">
              <node index="0" text="" resource-id="android:id/expand_button" class="android.widget.FrameLayout" content-desc="Expand" bounds="[891,1091][1038,1309]" />
            </node>
          </node>
        </node>
        <node index="1" text="" resource-id="com.android.systemui:id/expandableNotificationRow" class="android.widget.FrameLayout" content-desc="" bounds="[42,1487][1038,1705]">
          <node index="0" text="Backing up photos" resource-id="android:id/title" class="android.widget.TextView" content-desc="" bounds="[179,1539][482,1590]" />
          <node index="1" text="" resource-id="android:id/expand_button" class="android.widget.FrameLayout" content-desc="Expand" bounds="[891,1487][1038,1705]" />
        </node>
        </hierarchy>
        """;

    [Fact]
    public void ExpandArrow_IsTheOneOnTheTitlesLine_OfOurCard()
    {
        Assert.Equal((964, 1596), BackupServiceProbe.ExpandArrowFor(Shade, "Backing up photos"));
    }

    [Fact]
    public void ExpandArrow_OfAnotherCard_IsNotTakenForOurs()
    {
        Assert.Equal((964, 1200), BackupServiceProbe.ExpandArrowFor(Shade, "Set a screen lock")); // the security notice's own arrow
        Assert.NotEqual(BackupServiceProbe.ExpandArrowFor(Shade, "Set a screen lock"), BackupServiceProbe.ExpandArrowFor(Shade, "Backing up photos"));
    }

    [Fact]
    public void NoCard_OrNoArrow_GivesNothing_SoTheCheckUsesItsOldSpot()
    {
        Assert.Null(BackupServiceProbe.ExpandArrowFor(Shade, "Backup paused"));
        const string noArrow = """<hierarchy><node index="0" text="Backing up photos" resource-id="android:id/title" bounds="[179,1539][482,1590]" /></hierarchy>""";
        Assert.Null(BackupServiceProbe.ExpandArrowFor(noArrow, "Backing up photos"));
    }

    [Fact]
    public void StepB3_TapsTheArrowFromTheDump_BeforeTheOldSpot()
    {
        var steps = File.ReadAllText(Path.Combine(RepoRoot(), "tools", "PhotoLibrary.VisualChecks", "Checks", "PhoneBackupServiceCheck.Steps.cs"));

        Assert.Contains("var arrow = BackupServiceProbe.ExpandArrowFor(dump, \"Backing up photos\");", steps);
        Assert.Contains("var (x, y) = arrow ?? (", steps); // the old spot only when no arrow is found
    }

    [Fact]
    public void TheChecksHeadline_IsTheAppsSentence_ForOneItemNotAccepted()
    {
        Assert.Equal("Backup finished · 1 item could not be backed up", PhoneBackupAccessCheck.FinishedOneNotAccepted);
        var app = File.ReadAllText(Path.Combine(RepoRoot(), "src", "PhotoLibrary.Backup", "Engine", "BackupRunResult.cs"));
        Assert.Contains("$\"Backup finished · {count} {(count == 1 ? \"item\" : \"items\")} could not be backed up\"", app);
    }

    [Fact]
    public void B7_And3R_WaitForTheHonestHeadline_WhenAnItemIsNotAccepted()
    {
        var tab = File.ReadAllText(Path.Combine(RepoRoot(), "tools", "PhotoLibrary.VisualChecks", "Checks", "PhoneBackupAccessCheck.Tab.cs"));
        Assert.Equal(2, CountOf(tab, "WaitRunCompleteAsync(300, FinishedOneNotAccepted)")); // B7: the run with the files, and the run after "Back up again"
        Assert.Contains("private async Task<bool> WaitRunCompleteAsync(int seconds, string headline = \"Backup complete\")", tab);

        var screens = File.ReadAllText(Path.Combine(RepoRoot(), "tools", "PhotoLibrary.VisualChecks", "Checks", "ScreenFitCheck.Backup.cs"));
        Assert.Contains(".includes('could not be backed up')", screens); // 3.R seeds one "Not accepted" row
        Assert.DoesNotContain(".includes('Backup complete')", screens);
    }

    [Fact]
    public void B7b_WaitsForTheHonestHeadline_WhenTheServerRefusesTheFile()
    {
        var final = File.ReadAllText(Path.Combine(RepoRoot(), "tools", "PhotoLibrary.VisualChecks", "Checks", "PhoneBackupAccessCheck.Final.cs"));
        Assert.Equal(1, CountOf(final, "WaitRunCompleteAsync(180, FinishedOneNotAccepted)")); // the refused run ends with a Not accepted item
        Assert.DoesNotContain("WaitRunCompleteAsync(180)", final);
    }

    private static int CountOf(string text, string part)
    {
        var count = 0;
        for (var at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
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
