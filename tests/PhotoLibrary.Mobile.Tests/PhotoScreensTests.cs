using System.Text.RegularExpressions;

namespace PhotoLibrary.Mobile.Tests;

/// <summary>
/// Task 3.3b: the photo grid, the viewer and the Trash page in the app. Like the other tests of this project they read the
/// app's files as text: they need no phone and no MAUI. (The rules themselves are tested in PhotoLibrary.UI.Tests.)
/// </summary>
public class PhotoScreensTests
{
    private static string RepoFile(params string[] relativePath) =>
        File.ReadAllText(Path.Combine([MobileProjectFiles.Folder, "..", "..", .. relativePath]));

    // ----- The request chain -----

    [Fact]
    public void GridAndTrashClients_UseTheSameRequestChainAsApiClient()
    {
        var program = MobileProjectFiles.Read("MauiProgram.cs");

        // One factory builds the page HttpClient (token handler + address, home network, identity check); all three use it.
        Assert.Contains("new ApiClient(NewPageClient(services))", program);
        Assert.Contains("new TimelineClient(NewPageClient(services))", program);
        Assert.Contains("new TrashClient(NewPageClient(services))", program);
        var factory = Regex.Match(program, @"private static HttpClient NewPageClient.*?\n\s+};", RegexOptions.Singleline).Value;
        Assert.Contains("new AuthorizingHandler(", factory);
        Assert.Contains("NewChain(services)", factory);
        Assert.Contains("ServerHandlers.Create(", program);
    }

    // ----- Photos and videos through the app -----

    [Fact]
    public void Files_AreServedThroughTheApp_WithTheSameGuardsButNoToken()
    {
        var program = MobileProjectFiles.Read("MauiProgram.cs");
        var page = MobileProjectFiles.Read("MainPage.xaml.cs");

        // The file client has the chain (address, home network, identity) but NOT the token handler: a signed link needs none.
        Assert.Contains("new FileProxy(NewClient(services))", program);
        Assert.DoesNotContain("new FileProxy(NewPageClient", program);
        Assert.Contains("services.AddSingleton<AppFileRequests>()", program);
        Assert.Contains("blazorWebView.WebResourceRequested += files.OnWebResourceRequested;", page);
    }

    [Fact]
    public void Files_AreNotLoadedFromHttp_SoMixedContentIsNotSwitchedOn()
    {
        // Found on the phone: no MixedContentMode makes the WebView load a picture from http into the https page. The page asks
        // the app (https://0.0.0.1/api/v1/files/...) instead. "Always allow" would only weaken the page.
        var sourceFiles = Directory.EnumerateFiles(MobileProjectFiles.Folder, "*.*", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Where(file => file.EndsWith(".cs", StringComparison.Ordinal) || file.EndsWith(".xaml", StringComparison.Ordinal))
            .ToList();

        Assert.DoesNotContain(sourceFiles, file => File.ReadAllText(file).Contains("MixedContent", StringComparison.Ordinal));
        Assert.DoesNotContain("new FileLinks(", MobileProjectFiles.Read("MauiProgram.cs")); // no server address in the links
    }

    [Fact]
    public void FileRequests_AreDecidedByTheTestedRules_AndEverythingElseUnderApiIsRefused()
    {
        var requests = MobileProjectFiles.Read("Connect", "AppFileRequests.cs");

        Assert.Contains("FileRequestRules.Decide(e.Method, e.Uri)", requests);
        Assert.Contains("case FileRequestDecision.Refuse:", requests);
        Assert.Contains("case FileRequestDecision.LeaveToApp:", requests);
        Assert.DoesNotContain("new HttpClient(", requests);
    }

    [Fact]
    public void TheStreamThePageReads_CanSkipWithoutReading_AndNeverThrowsIntoTheWebView()
    {
        // The ready-made .NET adapter skips by reading: a jump to the end of a 300 MB video would read all of it.
        var stream = MobileProjectFiles.Read("Connect", "FileInputStream.cs");

        Assert.Contains("override long Skip(long byteCount)", stream);
        Assert.Contains("stream.Seek(byteCount, SeekOrigin.Current)", stream);
        Assert.Contains("override int Available()", stream);
        Assert.Equal(3, Regex.Matches(stream, @"throw new Java\.IO\.IOException").Count); // Read(), Read(buffer), Skip: a .NET exception in native code kills the app
    }

    // ----- Styles and scripts -----

    [Fact]
    public void SharedStylesAndScripts_AreLinkedInTheApp()
    {
        var index = MobileProjectFiles.Read("wwwroot", "index.html");

        Assert.True(index.IndexOf("_content/PhotoLibrary.UI/css/photolibrary.css", StringComparison.Ordinal)
            < index.IndexOf("href=\"app.css\"", StringComparison.Ordinal), "the shared style sheet must come first");

        // Every script that a shared component loads exists in the shared project (the app serves it as _content/PhotoLibrary.UI/...).
        var scripts = Directory.EnumerateFiles(Path.Combine(MobileProjectFiles.Folder, "..", "PhotoLibrary.UI", "Components"), "*.razor", SearchOption.AllDirectories)
            .SelectMany(file => Regex.Matches(File.ReadAllText(file), @"_content/PhotoLibrary\.UI/(js/[\w.-]+\.js)").Select(match => match.Groups[1].Value))
            .Distinct()
            .ToList();
        Assert.NotEmpty(scripts);
        Assert.All(scripts, script => Assert.True(File.Exists(Path.Combine(MobileProjectFiles.Folder, "..", "PhotoLibrary.UI", "wwwroot", script)), script));
        Assert.Contains("PhotoLibrary.UI.csproj", MobileProjectFiles.Read("PhotoLibrary.Mobile.csproj")); // reference: its wwwroot is served
    }

    [Fact]
    public void MonthHeaders_GetALittleInsetInTheApp()
    {
        Assert.Contains("--month-header-inset: 12px;", MobileProjectFiles.Read("wwwroot", "app.css"));
        Assert.Contains("padding-left: var(--month-header-inset, 0px);", RepoFile("src", "PhotoLibrary.UI", "wwwroot", "css", "photolibrary.css"));
    }

    // ----- Layout and pages -----

    [Fact]
    public void BottomBar_HasPhotosBackupTrashAndSettings()
    {
        var bar = MobileProjectFiles.Read("Components", "Layout", "BottomBar.razor");

        var tabs = Regex.Matches(bar, @"new\(""(?<path>[^""]*)"", ""(?<label>[^""]+)"", ""(?<id>[^""]+)""").Select(m => (m.Groups["path"].Value, m.Groups["label"].Value)).ToList();
        Assert.Equal([("", "Photos"), ("backup", "Backup"), ("trash", "Trash"), ("settings", "Settings")], tabs); // the Backup tab came with task 3.8d
        Assert.Contains("Navigation.NavigateTo(tab.Path, replace: true)", bar); // tapping around does not pile up history
    }

    [Theory]
    [InlineData("Photos.razor", "@page \"/\"")]
    [InlineData("Trash.razor", "@page \"/trash\"")]
    [InlineData("Settings.razor", "@page \"/settings\"")]
    public void TabPages_UseTheTabsLayout(string file, string route)
    {
        var page = MobileProjectFiles.Read("Components", "Pages", file);

        Assert.Contains(route, page);
        Assert.Contains("@layout TabsLayout", page);
        Assert.Contains("<BottomBar />", MobileProjectFiles.Read("Components", "Layout", "TabsLayout.razor"));
    }

    [Theory]
    [InlineData("Connect.razor")]
    [InlineData("Login.razor")]
    public void ConnectAndLogin_HaveNoBottomBar(string file)
    {
        Assert.DoesNotContain("TabsLayout", MobileProjectFiles.Read("Components", "Pages", file));
    }

    [Fact]
    public void PhotosPage_HasAHeading_ForFocusOnNavigate_AndHidesTheVideoFullscreenButton()
    {
        var photos = MobileProjectFiles.Read("Components", "Pages", "Photos.razor");

        Assert.Contains("<h1", photos);
        Assert.Contains("<TimelineGrid HideVideoFullscreen=\"true\" ", photos); // the WebView has no video fullscreen
        var viewer = RepoFile("src", "PhotoLibrary.UI", "Components", "Viewer", "PhotoViewer.razor");
        Assert.Contains("controlslist=\"@(HideVideoFullscreen ? \"nofullscreen\" : null)\"", viewer);
        // The attribute alone still draws a grey button in the Android WebView: the style hides it.
        Assert.Contains("\"viewer-video no-fullscreen\"", viewer);
        Assert.Contains(".viewer-video.no-fullscreen::-webkit-media-controls-fullscreen-button", RepoFile("src", "PhotoLibrary.UI", "wwwroot", "css", "photolibrary.css"));
    }

    [Fact]
    public void PhotosPage_LetsAFingerSelectManyPhotos()
    {
        var photos = MobileProjectFiles.Read("Components", "Pages", "Photos.razor");

        Assert.Contains("AllowSelect=\"true\" LongPressSelects=\"true\"", photos);
        Assert.Matches(@"<Heading>[\s\S]*<h1 class=""tab-title"">Photos</h1>[\s\S]*</Heading>", photos); // the Select button stands beside the title
        // The page scrolls by itself near the bottom bar: the script finds the bar by this mark. The Undo message stands above the bar.
        Assert.Contains("data-bottom-bar", MobileProjectFiles.Read("Components", "Layout", "BottomBar.razor"));
        Assert.Contains("[data-bottom-bar]", RepoFile("src", "PhotoLibrary.UI", "wwwroot", "js", "dragselect.js"));
        Assert.Contains("--bottom-bar-height: 56px;", MobileProjectFiles.Read("wwwroot", "app.css"));
        Assert.Contains("+ var(--bottom-bar-height, 0px)); /* above the phone's bottom bar */", RepoFile("src", "PhotoLibrary.UI", "wwwroot", "css", "photolibrary.css"));
    }

    [Fact]
    public void ThePhone_AsksForNoPermissionToVibrate()
    {
        // The WebView vibrates by itself at the long press (task 5.1a). A vibration of our own would be the second one.
        Assert.DoesNotContain("VIBRATE", MobileProjectFiles.Read("Platforms", "Android", "AndroidManifest.xml"));
    }

    [Fact]
    public void SettingsPage_KeepsTheTestIdsOfTheOldHomePage()
    {
        var settings = MobileProjectFiles.Read("Components", "Pages", "Settings.razor");

        foreach (var id in new[] { "home-server-name", "home-title", "home-server-address", "home-user", "home-offline", "home-try-again", "change-server", "logout", "app-version" })
        {
            Assert.Contains($"data-testid=\"{id}\"", settings);
        }
    }

    // ----- Login that ends -----

    [Fact]
    public void TheAppGate_WatchesTheLogin_AndSendsThePersonToLoginWhenItEnds()
    {
        var gate = MobileProjectFiles.Read("Components", "AppGate.razor");

        Assert.Contains("Session.LoginStateChanged += OnLoginStateChanged;", gate);
        Assert.Contains("Session.LoginStateChanged -= OnLoginStateChanged;", gate);
        Assert.Contains("LoginWatch.ShouldGoToLogin(", gate);
    }
}
