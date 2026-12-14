using System.Text.RegularExpressions;

namespace PhotoLibrary.Mobile.Tests;

/// <summary>
/// Task 3.8d: the Backup tab, its list pages, the Wi-Fi setting, the battery card, "log out stops a backup first" and the old-WebView
/// message. They read the project files as text; the rules and the words are tested in PhotoLibrary.Backup.Tests and
/// PhotoLibrary.UI.Tests, and the real screens are checked on a real phone and on the emulator by check 3.8.
/// </summary>
public sealed partial class BackupTabTests
{
    private static string Page(string file) => MobileProjectFiles.Read("Components", "Pages", file);

    [Fact]
    public void TheBackupPage_DrawsTheFieldsOfBackupScreen_AndAsksNoRuleOfItsOwn()
    {
        var page = Page("Backup.razor");

        Assert.Contains("@page \"/backup\"", page);
        Assert.Contains("@layout TabsLayout", page);
        Assert.Contains("BackupScreen.From(", page); // every rule of the screen is in plain C#, tested on the PC
        foreach (var field in new[] { "screen.Headline", "screen.Detail", "screen.Percent", "screen.CanStart", "screen.StartNote", "screen.NeedsPermissions", "screen.ShowStop", "screen.StopEnabled", "screen.Counts", "screen.SendEstimate", "screen.RoomWarning", "screen.NotificationsNote", "screen.ShowBatteryHelp" })
        {
            Assert.Contains(field, page);
        }
    }

    [Fact]
    public void TheBackupPage_HasTheTestIdsOfTheCheck()
    {
        var page = Page("Backup.razor");

        foreach (var id in new[] { "backup-page", "backup-title", "backup-card", "backup-headline", "backup-detail", "backup-bar", "backup-start", "backup-stop", "backup-start-note", "backup-estimate", "backup-room-warning", "backup-notifications-note", "backup-setup-card", "backup-setup-button", "backup-permissions-link", "backup-battery-card", "backup-battery-button", "backup-counts", "backup-wifi", "backup-wifi-only", "backup-wifi-and-mobile" })
        {
            Assert.Contains($"data-testid=\"{id}\"", page);
        }

        Assert.Contains("data-testid=\"@($\"count-{id}\")\"", page); // one test id per count: count-backed-up, count-waiting, ...
    }

    [Fact]
    public void ThePermissionCard_SaysItsOneSentenceOnce_AndNoSecondLine()
    {
        var page = Page("Backup.razor");
        var card = Regex.Match(page, "<section class=\"calm-box backup-setup-card\".*?</section>", RegexOptions.Singleline).Value;

        Assert.Single(Regex.Matches(card, "@BackupTexts\\.SetUpCardText")); // the sentence, once
        Assert.DoesNotContain("NotReadyHeadline", card);                    // not the old second line
        Assert.Contains("BackupTexts.SetUpBackupButton", card);             // and the button stays
        Assert.DoesNotContain("<p", card);
    }

    [Fact]
    public void TheBackupPage_StartsAndStopsThroughTheController_AndKeepsTheStopReason()
    {
        var page = Page("Backup.razor");

        Assert.Contains("Controller.Start()", page);
        Assert.Contains("Controller.Stop(StopReason.Person)", page);
        Assert.Contains("Controller.WifiOnly = value", page); // the setting acts at once, also during a run
    }

    [Fact]
    public void TheBackupPage_IsDrawnAgain_WhenTheControllerThePermissionsOrTheServerChange_AndLetsGoOfThemAtTheEnd()
    {
        var page = Page("Backup.razor");

        foreach (var source in new[] { "Controller.Changed", "Permissions.Changed", "Account.Changed", "Watch.Changed", "Watch.CameBackOnline" })
        {
            Assert.Contains($"{source} += ", page);
            Assert.Contains($"{source} -= ", page);
        }
    }

    [Fact]
    public void TheCountsThatHaveAList_AreButtonsToTheListAddress()
    {
        var page = Page("Backup.razor");

        Assert.Contains("BackupLists.Route(kind)", page);
        Assert.Contains("replace: true", Regex.Match(page, "private void OpenList.*").Value); // like every page: no history entry is left behind
    }

    [Fact]
    public void TheBatteryCard_OnlyOpensAndroidsOwnPage()
    {
        var page = Page("Backup.razor");

        Assert.Contains("BatteryHelp.Open(", page);
        Assert.DoesNotContain("IgnoreBatteryOptimization", page);
    }

    [Fact]
    public void TheWifiSetting_IsTwoRadioButtons_ForTheTwoChoices()
    {
        var page = Page("Backup.razor");

        Assert.Equal(2, Regex.Matches(page, "type=\"radio\"").Count);
        Assert.Contains("BackupTexts.WifiOnlyOption", page);
        Assert.Contains("BackupTexts.WifiAndMobileOption", page);
    }

    [Theory]
    [InlineData("Backup.razor")]
    [InlineData("BackupList.razor")]
    public void TheBackupPages_HaveNoRedAndNoErrorBox(string file)
    {
        // A backup that waits, pauses or cannot start (server off, a missing permission) is normal: calm words, no error colour.
        var page = Page(file);

        Assert.DoesNotContain("error-box", page);
        Assert.DoesNotContain("alert", page);
        Assert.DoesNotContain("button-danger", page);
        Assert.DoesNotContain("Danger=\"true\"", page);
    }

    [Fact]
    public void TheBackupCss_HasNoRed()
    {
        var css = MobileProjectFiles.Read("wwwroot", "app.css");
        var backup = css[css.IndexOf("The Backup tab (task 3.8d)", StringComparison.Ordinal)..];

        Assert.DoesNotMatch(@"#(?:[cde][0-9a-f]{2}[0-4][0-9a-f]{3}|[cde][0-9a-f][0-4][0-9a-f]{3})", backup);
        Assert.DoesNotMatch(@"bredb", backup);
        Assert.Contains("prefers-reduced-motion", backup); // the moving bar stands still for a person who asked for less motion
    }

    // ---------------------------------------------------------------- the list pages

    [Fact]
    public void TheListPage_ShowsTheRowsOfBackupLists_AndAsksBeforeBackingUpAgain()
    {
        var page = Page("BackupList.razor");

        Assert.Contains("@page \"/backup/{Kind}\"", page);
        Assert.Contains("BackupLists.KindFor(Kind)", page);
        Assert.Contains("BackupLists.Row(", page);
        Assert.Contains("<ConfirmDialog", page);
        Assert.Contains("Danger=\"false\"", page); // "Back up again" is not a thing to be afraid of
        Assert.Contains("Controller.BackUpAgainAsync(", page);
        Assert.Contains("Controller.TryAgainAsync(", page);
    }

    [Fact]
    public void TheListPage_HasNoThumbnails()
    {
        var page = Page("BackupList.razor");

        Assert.DoesNotContain("<img", page);
        Assert.DoesNotContain("thumbnail", page, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TheListPage_ShowsOnlyAPageOfRowsAtOnce()
    {
        var page = Page("BackupList.razor");

        Assert.Contains("_rows.Take(_shown)", page);
        Assert.Contains("BackupLists.ShowMore(", page);
    }

    [Fact]
    public void TheBottomBar_KeepsTheBackupTabLit_ForItsSubPages_AndATapGoesUpToTheTab()
    {
        var bar = MobileProjectFiles.Read("Components", "Layout", "BottomBar.razor");

        Assert.Contains("tab-backup", bar);
        Assert.Contains("path == \"backup-setup\"", bar);
        Assert.Contains("StartsWith(\"backup/\"", bar);
        Assert.Contains("CurrentPath() != tab.Path", bar);
    }

    // ---------------------------------------------------------------- log out and change server

    [Fact]
    public void LogOut_StopsARunningBackupFirst()
    {
        var settings = Page("Settings.razor");

        var stop = settings.IndexOf("Backup.StopAndWaitAsync(StopReason.LoggingOut", StringComparison.Ordinal);
        var logout = settings.IndexOf("Session.LogoutAsync(", StringComparison.Ordinal);
        Assert.True(stop > 0 && logout > stop, "the backup must be stopped before the login ends");
    }

    [Fact]
    public void LogOutAndConnect_AndAConfirmedPairing_StopARunningBackupFirst()
    {
        var connect = Page("Connect.razor");

        var stopSwitch = connect.IndexOf("await StopBackupFirstAsync();", StringComparison.Ordinal);
        var switchServer = connect.IndexOf("Switcher.SwitchAsync(", StringComparison.Ordinal);
        Assert.True(stopSwitch > 0 && switchServer > stopSwitch, "the backup must be stopped before the old server is logged out");

        var confirmed = connect[connect.IndexOf("private async Task PairConfirmedAsync", StringComparison.Ordinal)..];
        Assert.True(confirmed.IndexOf("StopBackupFirstAsync()", StringComparison.Ordinal) is > 0 and var s && s < confirmed.IndexOf("PairAsync(confirmed: true)", StringComparison.Ordinal));
        Assert.Contains("StopAndWaitAsync(StopReason.LoggingOut", connect);
    }

    // ---------------------------------------------------------------- the old WebView

    [Fact]
    public void TheApp_ShowsANativeMessageInsteadOfTheWebPages_WhenTheWebViewIsTooOld()
    {
        var app = MobileProjectFiles.Read("App.xaml.cs");
        var oldPage = MobileProjectFiles.Read("OldWebViewPage.cs");

        Assert.Contains("WebViewCheck.State() == WebViewState.TooOld ? new OldWebViewPage() : new MainPage(_files)", app);
        Assert.DoesNotContain("BlazorWebView", oldPage); // a native page: the web page cannot start here
        Assert.Contains("WebViewRules.Title", oldPage);
        Assert.Contains("WebViewRules.Message", oldPage);
        Assert.Contains("WebViewRules.PlayStoreAddress", oldPage);
        Assert.Contains("WebViewRules.WebAddress", oldPage); // a phone without the Play Store app
    }

    [Fact]
    public void TheWebViewVersion_IsReadFromAndroid_AndThePretendFileIsDebugOnly()
    {
        var check = MobileProjectFiles.Read("Platforms", "Android", "WebViewCheck.cs");

        Assert.Contains("CurrentWebViewPackage?.VersionName", check);
        Assert.DoesNotContain("DebugWebViewPretend", DebugBlocks.WithoutDebugCode(check)); // a Release app has no such code path
        Assert.DoesNotContain("webview-pretend", DebugBlocks.WithoutDebugCode(check));

        var pretend = MobileProjectFiles.Read("DebugWebView", "DebugWebViewPretend.cs");
        Assert.StartsWith("#if DEBUG", pretend.TrimStart(), StringComparison.Ordinal);
        Assert.EndsWith("#endif", pretend.TrimEnd(), StringComparison.Ordinal);
    }
}
