using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>
/// The Android Back button rules that are ours (task 3.3c). MAUI already goes back through the page's history (that closes the
/// viewer) and Android leaves the app when there is nothing to go back to; we only test our part.
/// </summary>
public class BackButtonTests
{
    private static BackAction Decide(string page, bool questionOpen = false, string? connectFrom = null) =>
        BackButtonRules.Decide(new BackSituation(page, questionOpen, connectFrom));

    // ----- The rules -----

    [Theory]
    [InlineData("https://0.0.0.1/", "https://0.0.0.1/", "")]
    [InlineData("https://0.0.0.1/", "https://0.0.0.1/#viewer", "#viewer")]
    [InlineData("https://0.0.0.1/", "https://0.0.0.1/trash", "trash")]
    [InlineData("https://0.0.0.1/", "https://0.0.0.1/?month=2025-07#viewer", "?month=2025-07#viewer")]
    public void RelativeAddress_KeepsTheViewerFragment(string baseUri, string uri, string expected)
    {
        // Blazor's ToBaseRelativePath drops the #fragment; the Back button needs it to know that the viewer is open.
        Assert.Equal(expected, BackButtonRules.RelativeAddress(baseUri, uri));
    }

    [Theory]
    [InlineData("")]
    [InlineData("settings")]
    public void Back_WhenTheViewerSaysItIsOpen_IsLeftToMauiEvenWithoutAFragmentInTheAddress(string page)
    {
        // In the phone app the page does not always tell about the #viewer address change: the viewer tells it itself.
        Assert.Equal(BackAction.LeaveToSystem, BackButtonRules.Decide(new BackSituation(page, false, null, ViewerIsOpen: true)));
    }

    [Fact]
    public void ViewerIsOpen_FollowsTheViewerAndTellsTheAppEachTime()
    {
        var controller = new BackController();
        var changes = 0;
        controller.Changed += () => changes++;
        Assert.False(controller.ViewerIsOpen);

        var registration = controller.ViewerOpened();
        Assert.True(controller.ViewerIsOpen);

        registration.Dispose();
        Assert.False(controller.ViewerIsOpen);
        Assert.Equal(2, changes); // the phone app paints the screen edges black and back from these two calls
    }

    [Fact]
    public void ViewerRegistration_SwitchesBackToMauiWhileTheViewerIsOpen()
    {
        var controller = new BackController();
        controller.PageChanged("");
        Assert.Equal(BackAction.MoveToBackground, controller.Current);

        var registration = controller.ViewerOpened();
        Assert.Equal(BackAction.LeaveToSystem, controller.Current);

        registration.Dispose();
        registration.Dispose(); // twice is fine
        Assert.Equal(BackAction.MoveToBackground, controller.Current);
    }

    [Fact]
    public void ViewerRegistration_AQuestionOverTheViewerStillComesFirst()
    {
        var controller = new BackController();
        controller.PageChanged("");
        using var viewer = controller.ViewerOpened();
        using var question = controller.QuestionOpened(() => Task.CompletedTask);
        Assert.Equal(BackAction.CancelQuestion, controller.Current);
    }

    [Fact]
    public void Back_WithTheViewerOpenOnPhotos_IsNotMovedToTheBackground()
    {
        // The address as the app really tells it (through RelativeAddress): the viewer is open, MAUI closes it.
        var page = BackButtonRules.RelativeAddress("https://0.0.0.1/", "https://0.0.0.1/#viewer");
        Assert.Equal(BackAction.LeaveToSystem, Decide(page));
    }

    [Theory]
    [InlineData("")]
    [InlineData("trash")]
    [InlineData("settings")]
    [InlineData("connect")]
    [InlineData("login")]
    public void Back_WithAQuestionOpen_CancelsIt(string page)
    {
        // The question comes first, on every page (also over the viewer on the Photos page).
        Assert.Equal(BackAction.CancelQuestion, Decide(page, questionOpen: true));
    }

    [Theory]
    [InlineData("trash")]
    [InlineData("settings")]
    [InlineData("/trash/")]
    [InlineData("Settings")]
    [InlineData("trash?x=1")]
    public void Back_OnTrashOrSettings_GoesToPhotos(string page)
    {
        Assert.Equal(BackAction.GoToPhotos, Decide(page));
    }

    [Fact]
    public void Back_OnSetUpBackup_GoesBackToTheBackupTab()
    {
        Assert.Equal(BackAction.GoToBackup, Decide("backup-setup"));
        Assert.Equal(BackAction.CancelQuestion, Decide("backup-setup", questionOpen: true));
    }

    [Theory]
    [InlineData("backup/deleted")]
    [InlineData("backup/not-accepted")]
    [InlineData("backup/too-big")]
    [InlineData("/Backup/Deleted/")]
    public void Back_OnOneOfTheBackupLists_GoesBackToTheBackupTab(string page)
    {
        Assert.Equal(BackAction.GoToBackup, Decide(page));
        Assert.Equal(BackAction.CancelQuestion, Decide(page, questionOpen: true)); // "Back up again?" is open: Back means Cancel
    }

    [Fact]
    public void Back_OnTheBackupTab_GoesToPhotos()
    {
        Assert.Equal(BackAction.GoToPhotos, Decide("backup"));
    }

    [Fact]
    public async Task BackOnABackupList_GoesToTheBackupTab_ThenToPhotos()
    {
        var pages = new Pages();
        pages.Controller.PageChanged("backup/deleted");
        await pages.Controller.HandleBackAsync();
        Assert.Equal(["backup"], pages.Visited);

        pages.Controller.PageChanged("backup");
        await pages.Controller.HandleBackAsync();
        Assert.Equal(["backup", ""], pages.Visited);
    }

    [Fact]
    public void Back_OnConnectOpenedFromSettings_GoesBackToSettings()
    {
        Assert.Equal(BackAction.GoToSettings, Decide("connect", connectFrom: "settings"));
    }

    [Fact]
    public void Back_OnConnectOpenedFromLogin_GoesBackToLogin()
    {
        Assert.Equal(BackAction.GoToLogin, Decide("connect", connectFrom: "login"));
    }

    [Theory]
    [InlineData("login")]
    [InlineData("connect")] // the first Connect screen: nobody opened it from a page
    public void Back_OnLoginOrFirstConnect_MovesTheAppToTheBackground(string page)
    {
        // Like Google Photos: the app is not closed, so it comes back as it was.
        Assert.Equal(BackAction.MoveToBackground, Decide(page));
    }

    [Fact]
    public void Back_OnPhotos_MovesTheAppToTheBackground()
    {
        Assert.Equal(BackAction.MoveToBackground, Decide(""));
    }

    [Theory]
    [InlineData("#viewer")] // the viewer is open: MAUI goes back in the history, which closes it
    [InlineData("?x=1#viewer")]
    public void Back_WithTheViewerOpen_IsLeftToMauiToCloseIt(string page)
    {
        Assert.Equal(BackAction.LeaveToSystem, Decide(page));
    }

    [Fact]
    public void Back_WithAQuestionOverTheViewer_StillCancelsTheQuestionFirst()
    {
        Assert.Equal(BackAction.CancelQuestion, Decide("#viewer", questionOpen: true));
    }

    [Theory]
    [InlineData("somewhere-else")]
    [InlineData("login#viewer")]
    public void Back_OnAnUnknownPage_IsLeftToTheSystem(string page)
    {
        Assert.Equal(BackAction.LeaveToSystem, Decide(page));
    }

    [Fact]
    public void WhereConnectWasOpenedFrom_OnlyCountsOnTheConnectPage()
    {
        Assert.Equal(BackAction.GoToPhotos, Decide("trash", connectFrom: "settings"));
        Assert.Equal(BackAction.MoveToBackground, Decide("login", connectFrom: "settings"));
    }

    // ----- The controller: keeps the facts and runs the answer -----

    private sealed class Pages
    {
        public List<string> Visited { get; } = [];

        public BackController Controller { get; } = new();

        public Pages()
        {
            Controller.Navigate = page =>
            {
                Visited.Add(page);
                return Task.CompletedTask;
            };
        }
    }

    [Fact]
    public async Task BackWithAQuestionOpen_CancelsTheQuestion_AndStaysOnThePage()
    {
        var pages = new Pages();
        pages.Controller.PageChanged("trash");
        var cancelled = 0;
        pages.Controller.QuestionOpened(() =>
        {
            cancelled++;
            return Task.CompletedTask;
        });

        var action = await pages.Controller.HandleBackAsync();

        Assert.Equal(BackAction.CancelQuestion, action);
        Assert.Equal(1, cancelled);
        Assert.Empty(pages.Visited);
    }

    [Fact]
    public async Task BackWithTwoQuestionsOpen_CancelsTheNewestOne()
    {
        var pages = new Pages();
        var cancelled = new List<string>();
        pages.Controller.QuestionOpened(() => { cancelled.Add("first"); return Task.CompletedTask; });
        pages.Controller.QuestionOpened(() => { cancelled.Add("second"); return Task.CompletedTask; });

        await pages.Controller.HandleBackAsync();

        Assert.Equal(["second"], cancelled);
    }

    [Fact]
    public async Task AQuestionThatIsGone_IsNotCancelledByBack()
    {
        var pages = new Pages();
        pages.Controller.PageChanged("trash");
        var question = pages.Controller.QuestionOpened(() => Task.CompletedTask);
        question.Dispose();
        question.Dispose(); // twice is fine

        var action = await pages.Controller.HandleBackAsync();

        Assert.Equal(BackAction.GoToPhotos, action); // no question: the page rule applies
        Assert.Equal([""], pages.Visited);
    }

    [Fact]
    public async Task BackOnSettings_GoesToPhotos()
    {
        var pages = new Pages();
        pages.Controller.PageChanged("settings");

        await pages.Controller.HandleBackAsync();

        Assert.Equal([""], pages.Visited);
    }

    [Fact]
    public async Task BackOnConnectFromSettings_GoesToSettings_AndForgetsItWhenConnectIsLeft()
    {
        var pages = new Pages();
        pages.Controller.ConnectIsOpenedFrom("settings"); // Settings says so, then opens Connect
        pages.Controller.PageChanged("connect");
        Assert.Equal(BackAction.GoToSettings, pages.Controller.Current);

        await pages.Controller.HandleBackAsync();
        Assert.Equal(["settings"], pages.Visited);

        pages.Controller.PageChanged("settings");
        pages.Controller.PageChanged("connect"); // opened another way this time
        Assert.Equal(BackAction.MoveToBackground, pages.Controller.Current);
    }

    [Fact]
    public async Task BackOnPhotos_ChangesNoPage_AndAsksTheAppToGoToTheBackground()
    {
        var pages = new Pages();
        pages.Controller.PageChanged("");

        var action = await pages.Controller.HandleBackAsync();

        Assert.Equal(BackAction.MoveToBackground, action);
        Assert.Empty(pages.Visited);
    }

    [Fact]
    public async Task OpeningTheViewer_GivesBackToMauiUntilItCloses()
    {
        var pages = new Pages();
        pages.Controller.PageChanged("");
        Assert.Equal(BackAction.MoveToBackground, pages.Controller.Current);

        pages.Controller.PageChanged("#viewer"); // the viewer adds "#viewer" to the address
        Assert.Equal(BackAction.LeaveToSystem, pages.Controller.Current);
        Assert.Equal(BackAction.LeaveToSystem, await pages.Controller.HandleBackAsync());

        pages.Controller.PageChanged(""); // closed again
        Assert.Equal(BackAction.MoveToBackground, pages.Controller.Current);
    }

    [Fact]
    public async Task Back_EndsTheSelection_BeforeAnythingElse()
    {
        var pages = new Pages();
        pages.Controller.PageChanged("");
        var ended = 0;
        IDisposable? selection = null;
        selection = pages.Controller.SelectionStarted(() =>
        {
            ended++;
            selection!.Dispose();
            return Task.CompletedTask;
        });

        Assert.Equal(BackAction.EndSelection, await pages.Controller.HandleBackAsync()); // the app is not moved to the background
        Assert.Equal(1, ended);
        Assert.Empty(pages.Visited);

        Assert.Equal(BackAction.MoveToBackground, await pages.Controller.HandleBackAsync()); // the next Back is as always
        Assert.Equal(1, ended);
    }

    [Fact]
    public async Task Back_AnswersTheQuestionFirst()
    {
        var pages = new Pages();
        pages.Controller.PageChanged("");
        var done = new List<string>();
        pages.Controller.SelectionStarted(() => { done.Add("selection"); return Task.CompletedTask; });
        var question = pages.Controller.QuestionOpened(() => { done.Add("question"); return Task.CompletedTask; }); // "Move 60 items to trash?"

        await pages.Controller.HandleBackAsync();
        Assert.Equal(["question"], done);

        question.Dispose();
        await pages.Controller.HandleBackAsync();
        Assert.Equal(["question", "selection"], done);
    }

    [Fact]
    public void ThePhone_IsToldWhenTheSituationChanges()
    {
        var controller = new BackController();
        var changes = 0;
        controller.Changed += () => changes++;

        controller.PageChanged("trash");
        var question = controller.QuestionOpened(() => Task.CompletedTask);
        question.Dispose();

        Assert.Equal(3, changes);
    }
}
