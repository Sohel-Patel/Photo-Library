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
    public void Back_OnLoginOrFirstConnect_LeavesTheApp(string page)
    {
        // "Leaves the app" = our rules say nothing: the system does its normal thing (the app goes to the background).
        Assert.Equal(BackAction.LeaveToSystem, Decide(page));
    }

    [Theory]
    [InlineData("")]
    [InlineData("#viewer")] // the viewer is open: MAUI goes back in the history, which closes it
    [InlineData("?x=1#viewer")]
    public void Back_OnPhotos_IsLeftToMauiAndAndroid(string page)
    {
        Assert.Equal(BackAction.LeaveToSystem, Decide(page));
    }

    [Fact]
    public void WhereConnectWasOpenedFrom_OnlyCountsOnTheConnectPage()
    {
        Assert.Equal(BackAction.GoToPhotos, Decide("trash", connectFrom: "settings"));
        Assert.Equal(BackAction.LeaveToSystem, Decide("login", connectFrom: "settings"));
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
        Assert.Equal(BackAction.LeaveToSystem, pages.Controller.Current);
    }

    [Fact]
    public async Task BackOnPhotos_DoesNothing_AndSaysItIsNotOurs()
    {
        var pages = new Pages();
        pages.Controller.PageChanged("");

        var action = await pages.Controller.HandleBackAsync();

        Assert.Equal(BackAction.LeaveToSystem, action);
        Assert.Empty(pages.Visited);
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
