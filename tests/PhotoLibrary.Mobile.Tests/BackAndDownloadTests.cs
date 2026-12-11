using System.Text.RegularExpressions;

namespace PhotoLibrary.Mobile.Tests;

/// <summary>
/// Task 3.3c: the Back button and Download in the app. Like the other tests of this project they read the app's files as
/// text: they need no phone and no MAUI. (The rules themselves are tested in PhotoLibrary.UI.Tests, <c>BackButtonTests</c> and
/// <c>DownloadTests</c>; the real thing is tested on the phone.)
/// </summary>
public class BackAndDownloadTests
{
    private static string RepoFile(params string[] relativePath) =>
        File.ReadAllText(Path.Combine([MobileProjectFiles.Folder, "..", "..", .. relativePath]));

    // ----- Back -----

    [Fact]
    public void BackButton_OurRulesAreHandedToAndroid_AndMauiKeepsItsOwn()
    {
        var activity = MobileProjectFiles.Read("Platforms", "Android", "MainActivity.cs");
        var callback = MobileProjectFiles.Read("Platforms", "Android", "AppBackCallback.cs");
        var program = MobileProjectFiles.Read("MauiProgram.cs");

        Assert.Contains("new AppBackCallback(OnBackPressedDispatcher, controller,", activity);
        Assert.Contains("services.AddSingleton<BackController>()", program);
        Assert.Contains("class AppBackCallback : OnBackPressedCallback", callback);
        Assert.Contains("_controller.Current != BackAction.LeaveToSystem", callback); // on only while Back is ours
        Assert.Contains("_dispatcher.AddCallback(this)", callback);
        // Nothing of MAUI's own Back handling is switched off or replaced.
        Assert.DoesNotContain("GoBack", callback + activity);
        Assert.DoesNotContain("override void OnBackPressed", activity);
    }

    [Fact]
    public void BackOnARootScreen_MovesTheTaskToTheBackground_InsteadOfClosingTheApp()
    {
        var activity = MobileProjectFiles.Read("Platforms", "Android", "MainActivity.cs");
        var callback = MobileProjectFiles.Read("Platforms", "Android", "AppBackCallback.cs");

        // The activity gives the callback the way to move the task; the callback uses it only when the tested rules say so.
        Assert.Contains("() => MoveTaskToBack(true)", activity);
        Assert.Contains("BackAction.MoveToBackground", callback);
        Assert.Contains("MainThread.BeginInvokeOnMainThread(_moveToBackground)", callback);
        Assert.DoesNotContain("Finish()", callback + activity); // never closes the activity itself
    }

    [Fact]
    public void ThePhotoGrid_TakesTheViewersHistoryEntryAwayBeforeThePageChanges()
    {
        // The guard is tested in PhotoLibrary.UI.Tests (ViewerHistoryGuardTests); here only that the grid uses it, and lets it go.
        var grid = RepoFile("src", "PhotoLibrary.UI", "Components", "Timeline", "TimelineGrid.razor");

        Assert.Contains("new ViewerHistoryGuard(Nav, () => _historyEntry, GoBackAsync,", grid);
        Assert.Contains("_historyGuard?.Dispose()", grid);
    }

    [Fact]
    public void TheBackButtonRules_AreNotRepeatedInTheApp()
    {
        // The app's callback only asks BackController; the decision is made by the tested rules in PhotoLibrary.UI.
        var callback = MobileProjectFiles.Read("Platforms", "Android", "AppBackCallback.cs");

        Assert.Contains("_controller.HandleBackAsync()", callback);
        Assert.DoesNotContain("\"trash\"", callback);
        Assert.DoesNotContain("\"settings\"", callback);
    }

    [Fact]
    public void TheBackWatch_TellsTheRulesWhichPageIsShown_AndHowToMove()
    {
        var routes = MobileProjectFiles.Read("Components", "Routes.razor");
        var watch = MobileProjectFiles.Read("Components", "BackWatch.razor");

        Assert.Contains("<BackWatch />", routes);
        Assert.Contains("Back.PageChanged(", watch);
        Assert.Contains("Navigation.LocationChanged += OnLocationChanged", watch);
        Assert.Contains("Navigation.NavigateTo(page, replace: true)", watch); // like a tap on the bottom bar: no history piles up
    }

    [Fact]
    public void TheQuestionDialog_SignsInToTheBackButton()
    {
        // Every question (Move to trash, Delete forever, Connect to a different server) is a ConfirmDialog.
        var dialog = RepoFile("src", "PhotoLibrary.UI", "Components", "ConfirmDialog.razor");

        Assert.Contains("back.QuestionOpened(() => InvokeAsync(CancelAsync))", dialog);
        Assert.Contains("_backRegistration?.Dispose()", dialog);
    }

    [Fact]
    public void ChangeServer_TellsTheBackButtonWhereToComeBackTo()
    {
        var settings = MobileProjectFiles.Read("Components", "Pages", "Settings.razor");
        var login = MobileProjectFiles.Read("Components", "Pages", "Login.razor");

        Assert.Contains("Back.ConnectIsOpenedFrom(\"settings\")", settings);
        Assert.Contains("Back.ConnectIsOpenedFrom(\"login\")", login);
    }

    [Fact]
    public void EveryPageChange_ReplacesTheHistoryEntry()
    {
        // The only history entry the app adds is the viewer's "#viewer" (and MAUI goes back through it). Any other pushed page would
        // leave an entry behind, and Back on the Photos page would walk into it instead of leaving the app.
        var files = Directory.EnumerateFiles(MobileProjectFiles.PathTo("Components"), "*.razor", SearchOption.AllDirectories).ToList();
        var calls = files.SelectMany(file => Regex.Matches(File.ReadAllText(file), @"NavigateTo\((?:[^;]|\n)*?\);").Select(match => (File: Path.GetFileName(file), Text: match.Value))).ToList();

        Assert.NotEmpty(calls);
        Assert.All(calls, call => Assert.True(call.Text.Contains("replace: true", StringComparison.Ordinal), $"{call.File}: {call.Text}"));
    }

    // ----- Download -----

    [Fact]
    public void Downloads_GoThroughTheDownloadManagerIntoDownloads()
    {
        var starter = MobileProjectFiles.Read("Connect", "AndroidDownloadStarter.cs");
        var program = MobileProjectFiles.Read("MauiProgram.cs");

        Assert.Contains("DownloadManager.Request", starter);
        Assert.Contains("SetDestinationInExternalPublicDir(Android.OS.Environment.DirectoryDownloads, fileName)", starter);
        Assert.Contains("manager.Enqueue(request)", starter);
        Assert.Contains("services.AddSingleton<IDownloadStarter, AndroidDownloadStarter>()", program);
    }

    [Fact]
    public void Downloads_NeedNoStoragePermission()
    {
        // From Android 10 on the DownloadManager saves into Downloads by itself. The app asks for no permission to WRITE the phone's files.
        // (Task 3.8b added READ permissions for the photos and videos that backup copies; they do not help downloads.)
        var manifest = MobileProjectFiles.Read("Platforms", "Android", "AndroidManifest.xml");

        Assert.DoesNotContain("WRITE_EXTERNAL_STORAGE", manifest);
        Assert.DoesNotContain("MANAGE_EXTERNAL", manifest);
    }

    [Fact]
    public void ThePhotosPage_GivesTheDownloadButtonToTheGuardedDownloader()
    {
        var photos = MobileProjectFiles.Read("Components", "Pages", "Photos.razor");
        var program = MobileProjectFiles.Read("MauiProgram.cs");

        Assert.Contains("OnDownload=\"Downloader.DownloadAsync\"", photos);
        Assert.Contains("@inject FileDownloader Downloader", photos);
        Assert.Contains("services.AddSingleton<FileDownloader>()", program);
    }

    [Fact]
    public void TheWebApp_KeepsItsNormalDownloadLink()
    {
        // The web app does not set OnDownload: the viewer keeps its <a download> link there.
        var web = RepoFile("src", "PhotoLibrary.Web", "Pages", "Home.razor");
        var viewer = RepoFile("src", "PhotoLibrary.UI", "Components", "Viewer", "PhotoViewer.razor");

        Assert.DoesNotContain("OnDownload", web);
        Assert.Contains("State.DownloadUrl is not null && OnDownload is null", viewer);
        Assert.Contains("href=\"@State.DownloadUrl\" download=\"@State.FileName\"", viewer);
    }
}
