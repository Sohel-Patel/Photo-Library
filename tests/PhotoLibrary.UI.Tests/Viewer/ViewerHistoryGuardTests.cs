using Microsoft.AspNetCore.Components;
using PhotoLibrary.UI.Viewer;

namespace PhotoLibrary.UI.Tests.Viewer;

/// <summary>
/// Task 3.3d, item (b): the page changes while the photo viewer is open (the login ended, or a different server was found).
/// The viewer's own history entry (<c>/#viewer</c>) must not be left behind, or Back needs two presses on the new page.
/// A pretend browser keeps the history list, so the tests can look at what is left in it.
/// </summary>
public class ViewerHistoryGuardTests
{
    private const string Base = "https://0.0.0.1/";

    /// <summary>A browser's history list: Navigate pushes or replaces, Back goes one step back and tells the page.</summary>
    private sealed class PretendBrowser : NavigationManager
    {
        private readonly List<string> _entries = [Base];
        private int _index;

        public PretendBrowser() => Initialize(Base, Base);

        public IReadOnlyList<string> Entries => _entries;

        public string Current => _entries[_index];

        /// <summary>Back would go somewhere: "Back on this page needs one more press".</summary>
        public bool CanGoBack => _index > 0;

        /// <summary>How many times history.back() was called.</summary>
        public int BackCalls { get; private set; }

        /// <summary>The browser never answers a step back (a broken page): nothing happens.</summary>
        public bool IgnoreBack { get; set; }

        protected override void NavigateToCore(string uri, NavigationOptions options) => _ = NavigateAsync(uri, ToAbsoluteUri(uri).ToString(), options);

        protected override void SetNavigationLockState(bool value)
        {
        }

        private async Task NavigateAsync(string typed, string uri, NavigationOptions options)
        {
            // The location-changing handlers get the address as it was typed ("login"), like in the phone app.
            if (!await NotifyLocationChangingAsync(typed, options.HistoryEntryState, false))
            {
                return;
            }

            if (options.ReplaceHistoryEntry)
            {
                _entries[_index] = uri;
            }
            else
            {
                _entries.RemoveRange(_index + 1, _entries.Count - _index - 1);
                _entries.Add(uri);
                _index++;
            }

            Uri = uri;
            NotifyLocationChanged(false);
        }

        /// <summary>history.back(): the address changes a moment later, like popstate in a real browser.</summary>
        public async Task BackAsync()
        {
            BackCalls++;
            if (IgnoreBack || _index == 0)
            {
                return;
            }

            await Task.Yield();
            _index--;
            Uri = _entries[_index];
            NotifyLocationChanged(false);
        }
    }

    // The viewer opens: the address gets "#viewer" (one history entry), like TimelineGrid.OnOpen does.
    private static async Task OpenViewerAsync(PretendBrowser browser)
    {
        browser.NavigateTo(Base + "#viewer");
        await Settled(() => browser.Current == Base + "#viewer");
    }

    private static async Task Settled(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(done(), "the browser did not settle");
    }

    private sealed class Viewer
    {
        public bool EntryExists { get; set; }
    }

    private static ViewerHistoryGuard NewGuard(PretendBrowser browser, Viewer viewer, TimeSpan? wait = null) =>
        new(browser, () => viewer.EntryExists, browser.BackAsync, wait ?? TimeSpan.FromSeconds(5));

    [Fact]
    public async Task ViewerTornDownByNavigation_LeavesNoHistoryEntry()
    {
        var browser = new PretendBrowser();
        var viewer = new Viewer();
        using var guard = NewGuard(browser, viewer);
        await OpenViewerAsync(browser);
        viewer.EntryExists = true;
        Assert.True(browser.CanGoBack); // [Photos, Photos#viewer]

        browser.NavigateTo("login", replace: true); // the login ended

        await Settled(() => browser.Current == Base + "login");
        Assert.Equal(Base + "login", browser.Entries[0]); // the Photos entry under the viewer's is replaced
        Assert.False(browser.CanGoBack); // one Back on the Login page leaves the app
        Assert.Equal(1, browser.BackCalls);
    }

    [Fact]
    public async Task PageChangeWithoutAViewer_IsNotHeldBack()
    {
        var browser = new PretendBrowser();
        var viewer = new Viewer { EntryExists = false };
        using var guard = NewGuard(browser, viewer);

        browser.NavigateTo("login", replace: true);

        await Settled(() => browser.Current == Base + "login");
        Assert.Equal(0, browser.BackCalls);
        Assert.False(browser.CanGoBack);
    }

    [Fact]
    public async Task OpeningAndClosingTheViewer_IsNotHeldBack()
    {
        // Same page, only the #viewer part changes: our own push, and Back from the viewer.
        var browser = new PretendBrowser();
        var viewer = new Viewer { EntryExists = true };
        using var guard = NewGuard(browser, viewer);

        await OpenViewerAsync(browser);
        await browser.BackAsync();

        Assert.Equal(Base, browser.Current);
        Assert.Equal(1, browser.BackCalls); // only our own call above
    }

    [Fact]
    public async Task IfTheBrowserNeverAnswersTheStepBack_ThePageStillChanges()
    {
        var browser = new PretendBrowser { IgnoreBack = true };
        var viewer = new Viewer();
        using var guard = NewGuard(browser, viewer, wait: TimeSpan.FromMilliseconds(50));
        await OpenViewerAsync(browser);
        viewer.EntryExists = true;

        browser.NavigateTo("connect", replace: true);

        await Settled(() => browser.Current == Base + "connect");
        Assert.Equal(1, browser.BackCalls);
    }

    [Fact]
    public async Task AfterTheViewerIsGone_ALaterPageChangeIsNotHeldBack()
    {
        // The viewer entry is gone after the first move: the next page change goes straight through.
        var browser = new PretendBrowser();
        var viewer = new Viewer();
        using var guard = NewGuard(browser, viewer);
        await OpenViewerAsync(browser);
        viewer.EntryExists = true;
        browser.NavigateTo("login", replace: true);
        await Settled(() => browser.Current == Base + "login");

        viewer.EntryExists = false;
        browser.NavigateTo("connect", replace: true);

        await Settled(() => browser.Current == Base + "connect");
        Assert.Equal(1, browser.BackCalls); // no second step back
    }

    [Fact]
    public async Task AGuardThatIsDisposed_LetsEverythingThrough()
    {
        var browser = new PretendBrowser();
        var viewer = new Viewer();
        var guard = NewGuard(browser, viewer);
        await OpenViewerAsync(browser);
        viewer.EntryExists = true;
        guard.Dispose();

        browser.NavigateTo("login", replace: true);

        await Settled(() => browser.Current == Base + "login");
        Assert.Equal(0, browser.BackCalls);
    }
}
