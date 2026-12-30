using System.Text.RegularExpressions;

namespace PhotoLibrary.Mobile.Tests;

/// <summary>
/// Task 3.4c: "Server is on / off" in the app: the chip, the calm box, Settings, and the window events that start and pause the
/// checks. Like the other tests of this project they read the app's files as text: they need no phone and no MAUI. (The rules
/// themselves, such as the 30 seconds and the words, are tested in PhotoLibrary.UI.Tests.)
/// </summary>
public class ServerStatusScreensTests
{
    private static string Page(string name) => MobileProjectFiles.Read("Components", "Pages", name + ".razor");

    // ----- The window events -----

    [Fact]
    public void App_PausesTheChecksWhenTheWindowStops_AndResumesThemWhenItIsBack()
    {
        var app = MobileProjectFiles.Read("App.xaml.cs");

        Assert.Contains("window.Stopped += (_, _) => _status.Pause();", app);
        var resumed = Regex.Match(app, @"window\.Resumed \+= .*?\};", RegexOptions.Singleline).Value;
        Assert.Contains("_trust.Reset();", resumed); // as before: ask who the server is
        Assert.Contains("_status.Resume()", resumed);
        // The very first start has no "Resumed": the window is on the screen when it is made.
        Assert.Matches(@"_ = _status\.Resume\(\);\s+return window;", app);
    }

    [Fact]
    public void App_NetworkChange_ForgetsTheYes_AndChecksAtOnce()
    {
        var app = MobileProjectFiles.Read("App.xaml.cs");

        var changed = Regex.Match(app, @"ConnectivityChanged \+= .*?\};", RegexOptions.Singleline).Value;
        Assert.Contains("_trust.Reset();", changed);
        Assert.Contains("_status.NetworkChanged()", changed);
    }

    [Fact]
    public void App_MakesTheWatchBeforeAnythingAsksTheServer()
    {
        // The watch must hear the answer of the app start (AppGate / AppStart), so the chip is right from the first frame.
        // The watch comes right after the trust and the file requests (task 3.8b added the backup permissions after it).
        Assert.Matches(@"public App\(ServerTrust trust, AppFileRequests files, ServerStatusWatch status, ", MobileProjectFiles.Read("App.xaml.cs"));
    }

    [Fact]
    public void TheWatchAndItsHelpers_AreRegisteredOnce_AsSingletons()
    {
        var program = MobileProjectFiles.Read("MauiProgram.cs");

        Assert.Contains("services.AddSingleton<ILastSeenStore, PreferencesLastSeenStore>();", program);
        Assert.Contains("services.AddSingleton(services => new ServerStatusWatch(", program);
        // The free-space call goes through the same chain as every page call (token, home network, "who are you?").
        Assert.Contains("new ServerStatusClient(NewPageClient(services))", program);
    }

    // ----- The chip and the calm box -----

    [Theory]
    [InlineData("Photos")]
    [InlineData("Trash")]
    [InlineData("Settings")]
    public void TheChip_IsInTheTitleRowOfEveryTab(string page)
    {
        var text = Page(page);

        Assert.Contains("<ServerStatusChip />", text);
        Assert.Contains("title-row", text);
    }

    [Fact]
    public void Settings_ShowsTheWatchsLine_TheStorage_AndCheckNow_WithNoRedBox()
    {
        var settings = Page("Settings");

        Assert.Contains("@Watch.Text", settings);
        Assert.Contains("@storage.Used", settings); // the words are made by StorageView, tested in PhotoLibrary.UI.Tests
        Assert.Contains("role=\"progressbar\"", settings); // a screen reader gets the bar, with its words
        Assert.Contains("aria-valuetext=", settings);
        Assert.Contains(">Check now</button>", settings);
        // The server is off most of the time: no red box and no "error" words on this page for an off server.
        Assert.DoesNotContain("error-box", settings);
        Assert.DoesNotContain("_offline", settings);
        // The storage is only shown with numbers of a server that is on (SettingsDetails.View gives none otherwise).
        Assert.Matches(@"@if \(Watch\.Status == ServerStatus\.Off\)\s*\{\s*<p class=""hint"" data-testid=""home-offline"">[^<]*</p>\s*\}\s*else if \(view\.RoomChecking\)", settings);
        Assert.Contains("@if (view.Storage is { } storage)", settings);
    }

    [Fact]
    public void Settings_LoadsAgainByItself_WhenTheServerIsBack()
    {
        var settings = Page("Settings");

        Assert.Contains("Watch.CameBackOnline += OnCameBackOnline;", settings);
        Assert.Contains("Watch.CameBackOnline -= OnCameBackOnline;", settings);
    }

    [Fact]
    public void TheLastSeenTime_IsKeptInPreferences_AsOnlyATime()
    {
        var store = MobileProjectFiles.Read("Connect", "PreferencesLastSeenStore.cs");

        Assert.Contains("Preferences.Default", store);
        Assert.Contains("ToUnixTimeMilliseconds", store);
        Assert.DoesNotContain("SecureStorage", store);
        Assert.DoesNotContain("token", store, StringComparison.OrdinalIgnoreCase);
    }
}
