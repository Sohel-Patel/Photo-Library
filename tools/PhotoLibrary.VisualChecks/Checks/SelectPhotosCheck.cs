using System.Diagnostics;
using Microsoft.Playwright;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 5.1, Part A (web): select many photos with the mouse, the keyboard and a finger, move them to the trash together, and Undo. Desktop (1280 x 800, mouse and
/// keys) and phone size (390 x 844, touch). It deletes, so it never touches <c>.devdata</c>: it makes its own small library (prefix <c>5.1-</c>, made-up pictures,
/// 20 photos per page, so months are not fully loaded). What the page shows is compared with what the server's API says.
/// Part B (a phone or an emulator, a real finger) is in <c>SelectPhotosCheck.Phone.cs</c>. Which part runs: <c>PL_CHECK_51_PARTS</c>, else B with <c>--device</c> and A without.
/// </summary>
public sealed partial class SelectPhotosCheck : IVisualCheck
{
    private const int PageSize = 20;
    private const string Dec = "2025-12", Nov = "2025-11", Oct = "2025-10", Sep = "2025-09";

    // Month, number of photos. November has more than 50 (the question) and several pages.
    private static readonly (string Month, int Count)[] Months = [(Dec, 8), (Nov, 60), (Oct, 12), (Sep, 30)];

    // A made-up person on the check's own server: the dev login is not needed.
    private readonly DevCredentials _member = DevCredentials.Create("check-select", Accounts.CheckAccounts.MadeUpPassword());

    private CheckRun _run = null!;
    private DevApi _api = null!;
    private Uri _server = null!;
    private CancellationToken _token;
    private IPage _page = null!;
    private string _size = "";
    private int _shot;
    private readonly List<string> _requests = []; // every POST to assets/trash and assets/restore

    public string Name => "5.1";

    public string Description => "Select many photos (checkbox, Shift+click, month header, keyboard, Select button), Delete, the question above 50, Undo; own small library, desktop and phone size. Part B (--device): the phone app with a real finger: long press, drag, scrolling at the edges, Back";

    public bool NeedsLogin => false;

    /// <summary>The parts of a run: what the variable says, or the part that fits: B when a device is named, else A.</summary>
    public static IReadOnlyList<string> ChooseParts(string? fromVariable, string? device)
    {
        if (string.IsNullOrWhiteSpace(fromVariable))
        {
            return [device is null ? "A" : "B"];
        }

        var parts = fromVariable.ToUpperInvariant().Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 && parts.All(part => part is "A" or "B")
            ? parts
            : throw new VisualCheckException("PL_CHECK_51_PARTS can hold A and B.");
    }

    public async Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken)
    {
        _run = run;
        _token = cancellationToken;
        var parts = ChooseParts(Environment.GetEnvironmentVariable("PL_CHECK_51_PARTS"), run.Device);
        run.Note($"check 5.1, part(s) {string.Join(", ", parts)}");
        StorageCopy.DeleteLeftovers(StorageCopy.DefaultParent);
        if (parts.Contains("A"))
        {
            await PartAAsync(run, cancellationToken);
        }

        if (parts.Contains("B"))
        {
            await PartBAsync(cancellationToken);
        }

        run.Check(StorageCopy.FindLeftovers(StorageCopy.DefaultParent).Count == 0, "No temp copy is left behind");
    }

    private async Task PartAAsync(CheckRun run, CancellationToken cancellationToken)
    {
        var copy = StorageCopy.CreateEmpty(StorageCopy.DefaultParent, StorageCopy.PrefixOfCheck51);
        CopyServer? server = null;
        try
        {
            server = await CopyServer.StartAsync(
                TempServer.FindRepoRoot(AppContext.BaseDirectory), copy,
                ["--AssetPageSize", $"{PageSize}", "--Auth:AccessTokenMinutes", "120", "--Auth:LoginAttemptsPerMinute", "1000"], cancellationToken);
            _server = server.Address;
            using var http = new HttpClient { BaseAddress = server.Address };
            await FillAsync(http, copy);

            await DesktopAsync();
            await PhoneSizeAsync();
            await OldServerAsync();
        }
        finally
        {
            if (server is not null)
            {
                await server.DisposeAsync();
                run.Check(server.ProcessGone && server.PortFree && server.FolderDeleted, "The check's server is stopped and its temp folder is deleted");
            }
            else
            {
                copy.Delete();
            }
        }

        run.CheckBrowserErrors();
    }

    private async Task FillAsync(HttpClient http, StorageCopy copy)
    {
        using (var setup = new HttpClient { BaseAddress = _server })
        {
            await Accounts.CheckAccounts.SetUpAsync(setup, _member, "Select PC", _token);
        }

        _api = await DevApi.LoginAsync(http, _member, _token);
        var pictures = Directory.CreateDirectory(Path.Combine(copy.Folder, "pictures")).FullName;
        var index = 0;
        foreach (var (month, count) in Months)
        {
            for (var i = 0; i < count; i++, index++)
            {
                var taken = new DateTime(int.Parse(month[..4]), int.Parse(month[5..]), 1 + (i % 28), 9 + (i / 28), 0, 0, DateTimeKind.Utc);
                await TusUpload.UploadAsync(http, ScreenFitLibrary.MakePicture(pictures, $"Picture-{index:D3}.jpg", index, 160, 120), taken, _token);
            }
        }

        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(120))
        {
            var ready = 0;
            foreach (var (month, _) in Months)
            {
                ready += (await _api.GetMonthAsync(month, _token)).Count(item => item.ThumbStatus == "Ready");
            }

            if (ready == index)
            {
                break;
            }

            await Task.Delay(500, _token);
        }

        _run.Check(clock.Elapsed < TimeSpan.FromSeconds(120), $"The check's own library is ready: {index} photos in {Months.Length} months, {PageSize} per page");
    }

    // ================================================================ desktop ================================================================

    private async Task DesktopAsync()
    {
        await OpenAsync("desktop", 1280, 800, touch: false);
        var dec = await IdsAsync(Dec);
        var nov = await IdsAsync(Nov);
        var oct = await IdsAsync(Oct);

        // ---- 1: outside selection mode ----
        await _page.Mouse.MoveAsync(1, 1);
        Check(!await CheckboxShownAsync(dec[1]), "1 no checkbox on a photo that nobody points at");
        await Cell(dec[1]).HoverAsync();
        Check(await CheckboxShownAsync(dec[1]), "1 the checkbox appears under the mouse");
        await ShotAsync("checkbox-under-the-mouse");
        await Cell(dec[1]).ClickAsync();
        await _page.GetByTestId("viewer").WaitForAsync();
        Check(true, "1 a click on the photo itself opens the viewer, as always");
        await _page.Keyboard.PressAsync("Escape");
        await _page.GetByTestId("viewer").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Detached });
        await _page.Mouse.MoveAsync(1, 1);

        // ---- 2: the checkbox starts selection mode, and nothing in the grid moves ----
        var before = await PlacesAsync();
        await ClickCheckboxAsync(dec[1]);
        await CountIsAsync(1, "2 a click on the checkbox starts selection mode");
        Check(before == await PlacesAsync(), "2 nothing in the grid moved (all photos, all month titles, the height of the page)");
        Check(await CheckboxShownAsync(dec[5]), "2 now every photo shows its checkbox");
        Check(await _page.GetByTestId("viewer").CountAsync() == 0, "2 the viewer did not open");
        await SelectedAreAsync([dec[1]], "2 that photo has its marks (class and aria-checked)");
        await AccessibilityTreeAsync();

        // ---- 3: add, remove, Shift+click over months that are not fully loaded ----
        await Cell(dec[3]).ClickAsync();
        await CountIsAsync(2, "3 a click on another photo adds it");
        await Cell(dec[3]).ClickAsync();
        await CountIsAsync(1, "3 a second click takes it out");
        await Cell(dec[6]).ClickAsync();
        await WatchDrawingAsync();
        await Cell(dec[4]).ClickAsync(new LocatorClickOptions { Modifiers = [KeyboardModifier.Shift] });
        await CountIsAsync(4, "3 Shift+click upwards selects the photos in between");
        Check(await DrawnCellsAsync() == 0, "3 selecting drew no photo again");
        await ShotAsync("range");

        // The owner's change after task 5.1: Shift+click on a SELECTED photo takes the range out (like a finger's drag that starts on one).
        await Cell(dec[5]).ClickAsync(new LocatorClickOptions { Modifiers = [KeyboardModifier.Shift] });
        await CountIsAsync(2, "3 Shift+click on a selected photo takes the range out");
        await SelectedAreAsync([dec[1], dec[6]], "3 the photos outside that range stay selected");
        await ShotAsync("range-deselected");
        await Cell(dec[4]).ClickAsync(new LocatorClickOptions { Modifiers = [KeyboardModifier.Shift] });
        await CountIsAsync(4, "3 Shift+click on a photo that is not selected selects the range again");

        await _page.EvaluateAsync("month => document.querySelector(`[data-month=\"${month}\"]`).scrollIntoView({ block: 'center' })", Oct);
        await Cell(oct[2]).WaitForAsync();
        await Cell(oct[2]).ClickAsync(new LocatorClickOptions { Modifiers = [KeyboardModifier.Shift] });
        var range = dec.Skip(4).Concat(nov).Concat(oct.Take(3)).Prepend(dec[1]).ToList();
        await CountIsAsync(range.Count, "3 Shift+click two months further down selects everything in between, also the pages that were not loaded");
        await SelectedAreAsync(range, "3 exactly the photos that the server lists between the two");
        await ShotAsync("range-over-months");

        // ---- 4: more than 50: the question ----
        await _page.Keyboard.PressAsync("Delete");
        await _page.GetByTestId("confirm-dialog").WaitForAsync();
        Check(await TextAsync("confirm-title") == $"Move {range.Count} items to trash?", $"4 the Delete key asks first: \"{await TextAsync("confirm-title")}\"");
        await ShotAsync("question");
        await _page.Keyboard.PressAsync("Escape");
        await _page.GetByTestId("confirm-dialog").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Detached });
        await CountIsAsync(range.Count, "4 Esc answers only the question: the selection stays");
        Check(_requests.Count == 0, "4 nothing was sent to the server");
        await _page.Keyboard.PressAsync("Escape");
        await BarGoneAsync("4 the next Esc ends selection mode");
        await SelectedAreAsync([], "4 no photo keeps a mark");

        // ---- 5: the month header, the Select button ----
        await _page.EvaluateAsync("() => window.scrollTo(0, 0)");
        Check(await _page.GetByTestId("month-select").CountAsync() == 0, "5 outside selection mode a month title is only text");
        await _page.GetByTestId("select-button").ClickAsync();
        await CountIsAsync(0, "5 the Select button starts with nothing selected");
        var header = Header(Nov);
        await header.ClickAsync();
        await CountIsAsync(60, "5 the title of November selects all 60, also the ones that were not loaded");
        Check(await header.GetAttributeAsync("aria-checked") == "true" && await header.GetAttributeAsync("aria-label") == "Select all of November 2025", "5 it is a checkbox with a name for a screen reader");
        await Cell(nov[0]).ClickAsync();
        Check(await header.GetAttributeAsync("aria-checked") == "mixed", "5 one photo less: the box shows \"some\"");
        await ShotAsync("month");
        await header.ClickAsync();
        await CountIsAsync(60, "5 a click selects the missing one");
        await header.ClickAsync();
        await BarGoneAsync("5 the next click takes them all out and ends selection mode");

        // ---- 6: only with the keyboard ----
        await Cell(dec[2]).FocusAsync();
        await _page.Keyboard.PressAsync("Space");
        await CountIsAsync(1, "6 Space selects the photo with the focus");
        await _page.Keyboard.PressAsync("Tab");
        await _page.Keyboard.PressAsync("Tab");
        await _page.Keyboard.PressAsync("Shift+Space");
        await CountIsAsync(3, "6 Tab, Tab, Shift+Space selects a range");
        await _page.Keyboard.PressAsync("Enter");
        await CountIsAsync(2, "6 in selection mode Enter takes the photo out (it does not open it)");
        await _page.Keyboard.PressAsync("Shift+Tab");
        await _page.GetByTestId("selection-cancel").FocusAsync();
        await _page.Keyboard.PressAsync("Enter");
        await BarGoneAsync("6 Cancel ends it");
        await Task.Delay(200, _token);
        var focused = await FocusedAsync();
        Check(focused == $"asset:{dec[3]:D}", $"6 after Cancel the focus is back on the photo that had it{(focused == $"asset:{dec[3]:D}" ? "" : $" (focus is on {focused})")}");

        // ---- 7: Delete: one request, the photos leave, the place stays ----
        await _page.EvaluateAsync("month => window.scrollBy(0, document.querySelector(`[data-month=\"${month}\"]`).getBoundingClientRect().top - 60)", Nov);
        await Cell(nov[1]).ClickAsync(new LocatorClickOptions { Position = new Position { X = 15, Y = 15 } });
        await Cell(nov[3]).ClickAsync();
        await Cell(nov[4]).ClickAsync();
        var kept = nov[0];
        var top = await TopAsync(kept);
        await _page.GetByTestId("selection-delete").ClickAsync();
        await MessageIsAsync("3 items moved to Trash", "7 three photos are deleted without a question");
        Check(_requests.SequenceEqual(["trash"]), $"7 it was one request ({string.Join(", ", _requests)})");
        await BarGoneAsync("7 selection mode is over");
        var shown = Stopwatch.StartNew();
        await SameMonthAsync(Nov, 57, "7 the grid shows what the server has, and the count is right");
        Check(Math.Abs(await TopAsync(kept) - top) < 1.5, $"7 the first photo that stayed is at the same place ({top:0.0} px, now {await TopAsync(kept):0.0} px)");
        Check(await FocusedAsync() == "undo-button", "7 the focus is on Undo");
        await _page.Mouse.MoveAsync(2, 400);
        await ShotAsync("undo");
        await _page.GetByTestId("undo-message").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Detached, Timeout = 15_000 });
        Check(shown.Elapsed.TotalSeconds is > 8 and < 12, $"7 the message goes away by itself after about 10 s ({shown.Elapsed.TotalSeconds:0.0} s)");

        // ---- 8: the photo at the top of the screen is deleted too ----
        var now = await IdsAsync(Nov);
        await _page.EvaluateAsync("() => window.scrollBy(0, 260)"); // the first row is above the screen
        var visible = (await _page.EvaluateAsync<string[]>("() => [...document.querySelectorAll('[data-asset]')].filter(c => c.getBoundingClientRect().bottom > 70 && c.getBoundingClientRect().top < innerHeight).map(c => c.dataset.asset)")).Select(Guid.Parse).ToList();
        await ClickCheckboxAsync(visible[3]);
        await Cell(visible[0]).ClickAsync();
        await Cell(visible[2]).ClickAsync();
        // The first photo on the screen that stays (it may be one that is only half on it).
        var stays = Guid.Parse(await _page.EvaluateAsync<string>("() => [...document.querySelectorAll('[data-asset]:not(.selected)')].find(c => c.getBoundingClientRect().bottom > 0).dataset.asset"));
        top = await TopAsync(stays);
        await _page.Keyboard.PressAsync("Delete");
        await MessageIsAsync("3 items moved to Trash", "8 the Delete key deletes");
        Check(Math.Abs(await TopAsync(stays) - top) < 1.5, $"8 the first photo that stays keeps its place ({top:0.0} px, now {await TopAsync(stays):0.0} px)");

        // ---- 9: the time stands still under the mouse; Undo ----
        await _page.GetByTestId("undo-message").HoverAsync();
        await Task.Delay(11_500, _token);
        Check(await _page.GetByTestId("undo-message").IsVisibleAsync(), "9 the message stays while the mouse is on it (11.5 s)");
        stays = Guid.Parse(await _page.EvaluateAsync<string>("() => [...document.querySelectorAll('[data-asset]')].find(c => c.getBoundingClientRect().bottom > 0).dataset.asset"));
        top = await TopAsync(stays);
        _requests.Clear();
        await _page.GetByTestId("undo-button").ClickAsync();
        await MessageIsAsync("3 items are back.", "9 Undo brings them back");
        Check(_requests.SequenceEqual(["restore"]), "9 with one request");
        await SameMonthAsync(Nov, 57, "9 every photo is at its right place again, and the count is right");
        Check(now.SequenceEqual(await IdsAsync(Nov)), "9 the server has the same photos as before the delete");
        Check(Math.Abs(await TopAsync(stays) - top) < 1.5, $"9 the photo at the top of the screen did not move ({top:0.0} px, now {await TopAsync(stays):0.0} px)");

        // ---- 10: a whole month: the question, the month disappears, Undo brings it back ----
        await _page.EvaluateAsync("() => window.scrollTo(0, 0)");
        await _page.GetByTestId("select-button").ClickAsync();
        await Header(Nov).ClickAsync();
        await CountIsAsync(57, "10 all of November is selected");
        await _page.GetByTestId("selection-delete").ClickAsync();
        await _page.GetByTestId("confirm-ok").ClickAsync();
        await MessageIsAsync("57 items moved to Trash", "10 after the question they are deleted");
        Check(await _page.Locator($"[data-month='{Nov}']").CountAsync() == 0, "10 the empty month is gone");
        await _page.GetByTestId("undo-button").ClickAsync();
        await MessageIsAsync("57 items are back.", "10 Undo brings the month back");
        await SameMonthAsync(Nov, 57, "10 with all its photos in order");
        Check((await MonthsShownAsync()).SequenceEqual([Dec, Nov, Oct, Sep]), "10 between the same months as before");

        // ---- 11: the server cannot be reached ----
        await _page.RouteAsync("**/api/v1/assets/trash", route => route.AbortAsync());
        await ClickCheckboxAsync(dec[0]);
        await Cell(dec[1]).ClickAsync();
        await _page.GetByTestId("selection-delete").ClickAsync();
        await _page.GetByText("The items could not be moved to the Trash. Please try again.").WaitForAsync();
        await CountIsAsync(2, "11 the delete did not work: a calm sentence, and the selection stays");
        await ShotAsync("delete-failed");
        await _page.UnrouteAsync("**/api/v1/assets/trash");
        await _page.RouteAsync("**/api/v1/assets/restore", route => route.AbortAsync());
        await _page.GetByTestId("selection-delete").ClickAsync();
        await MessageIsAsync("2 items moved to Trash", "11 Delete can be pressed again");
        await _page.GetByTestId("undo-button").ClickAsync();
        await MessageIsAsync("Undo did not work. The items are in the Trash for 30 days.", "11 when Undo does not work the message says where the photos are");
        await ShotAsync("undo-failed");
        await _page.UnrouteAsync("**/api/v1/assets/restore");
        await _page.GetByTestId("undo-button").ClickAsync();
        await MessageIsAsync("2 items are back.", "11 \"Try again\" brings them back");
        await SameMonthAsync(Dec, 8, "11 December is complete again");

        // ---- 12: leaving the page ends it ----
        await ClickCheckboxAsync(dec[0]);
        await CountIsAsync(1, "12 one photo is selected");
        await _page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Trash" }).FocusAsync();
        await _page.Keyboard.PressAsync("Enter");
        await _page.WaitForURLAsync("**/trash");
        await _page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Photos" }).ClickAsync();
        await Cell(dec[0]).WaitForAsync();
        Check(await _page.GetByTestId("selection-bar").CountAsync() == 0 && await _page.Locator(".cell.selected").CountAsync() == 0, "12 after another page nothing is selected any more");
    }

    // ================================================================ phone size (touch) ================================================================

    private async Task PhoneSizeAsync()
    {
        await OpenAsync("phone", 390, 844, touch: true);
        var dec = await IdsAsync(Dec);

        await Cell(dec[1]).TapAsync(new LocatorTapOptions { Position = new Position { X = 12, Y = 12 } });
        await _page.GetByTestId("viewer").WaitForAsync();
        Check(true, "1 a finger does not see a checkbox: a tap on the corner opens the photo");
        await _page.Keyboard.PressAsync("Escape");
        await _page.GetByTestId("viewer").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Detached });

        var before = await PlacesAsync();
        await _page.GetByTestId("select-button").TapAsync();
        await CountIsAsync(0, "2 the Select button starts selection mode");
        Check(before == await PlacesAsync(), "2 nothing in the grid moved");
        await Cell(dec[2]).TapAsync();
        await Cell(dec[3]).TapAsync();
        await CountIsAsync(2, "3 taps add photos");
        await Header(Dec).TapAsync();
        await CountIsAsync(8, "3 the month title selects the month");
        await Cell(dec[0]).TapAsync();
        await CountIsAsync(7, "3 a tap takes one out");
        await ShotAsync("selected");
        await BigEnoughAsync("selection-cancel", "selection-delete", "month-select", "select-button");

        _requests.Clear();
        await _page.GetByTestId("selection-delete").TapAsync();
        await MessageIsAsync("7 items moved to Trash", "4 Delete");
        await SameMonthAsync(Dec, 1, "4 one photo is left in December");
        await BigEnoughAsync("undo-button");
        await ShotAsync("undo");
        await _page.GetByTestId("undo-button").TapAsync();
        await MessageIsAsync("7 items are back.", "4 Undo");
        await SameMonthAsync(Dec, 8, "4 all of December is back in order");
        Check(_requests.SequenceEqual(["trash", "restore"]), "4 two requests in all");
        await _page.GetByTestId("undo-message").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Detached, Timeout = 15_000 });
        Check(true, "4 the message goes away by itself");

        // Very big text on a very narrow screen: nothing may be cut off or lie outside.
        var cdp = await _page.Context.NewCDPSessionAsync(_page);
        await cdp.SendAsync("Page.setFontSizes", new Dictionary<string, object> { ["fontSizes"] = new Dictionary<string, object> { ["standard"] = 32, ["fixed"] = 13 } });
        await _page.SetViewportSizeAsync(320, 568);
        await _page.GetByTestId("select-button").TapAsync();
        await Cell(dec[0]).TapAsync();
        await CountIsAsync(1, "5 text at 200 % on a 320 px screen");
        await InsideAsync("selection-cancel", "selection-count", "selection-delete");
        await ShotAsync("big-text-bar");
        await _page.GetByTestId("selection-delete").TapAsync();
        await MessageIsAsync("1 item moved to Trash", "5 Delete");
        await InsideAsync("undo-text", "undo-button");
        await ShotAsync("big-text-undo");
        await _page.GetByTestId("undo-button").TapAsync();
        await MessageIsAsync("1 item is back.", "5 Undo");
    }

    // ================================================================ a server that is not updated yet ================================================================

    private async Task OldServerAsync()
    {
        await OpenAsync("old-server", 1280, 800, touch: false, page => page.RouteAsync("**/api/v1/timeline/buckets", async route =>
        {
            var answer = await route.FetchAsync();
            var json = System.Text.Json.Nodes.JsonNode.Parse(await answer.TextAsync())!.AsObject();
            json.Remove("maxAssetsPerChange");
            await route.FulfillAsync(new RouteFulfillOptions { Response = answer, Body = json.ToJsonString() });
        }));
        var dec = await IdsAsync(Dec);
        Check(await _page.GetByTestId("select-button").CountAsync() == 0, "no Select button when the server cannot do it");
        await Cell(dec[1]).HoverAsync();
        Check(!await CheckboxShownAsync(dec[1]), "no checkbox under the mouse");
        await Cell(dec[1]).ClickAsync(new LocatorClickOptions { Position = new Position { X = 10, Y = 10 } });
        await _page.GetByTestId("viewer").WaitForAsync();
        Check(true, "a click on the corner opens the photo");
    }

    // ================================================================ helpers ================================================================

    private void Check(bool ok, string step) => _run.Check(ok, $"[{_size}] {step}");

    private async Task OpenAsync(string size, int width, int height, bool touch, Func<IPage, Task>? before = null)
    {
        _size = size;
        _page = await _run.NewPageAsync(width, height, touch);
        _page.Request += (_, request) =>
        {
            if (request.Method == "POST" && request.Url.Contains("/api/v1/assets/", StringComparison.Ordinal))
            {
                _requests.Add(request.Url[(request.Url.LastIndexOf('/') + 1)..]);
            }
        };
        _requests.Clear();
        if (before is not null)
        {
            await before(_page);
        }

        await PageLogin.LoginAsync(_run, _page, _server, _member);
        await Cell((await IdsAsync(Dec))[0]).WaitForAsync();
        await _page.WaitForLoadStateAsync(LoadState.NetworkIdle);
    }

    private async Task<List<Guid>> IdsAsync(string month) => [.. (await _api.GetMonthAsync(month, _token)).Select(item => item.Id)];

    private ILocator Cell(Guid id) => _page.Locator($"[data-asset='{id:D}']");

    private ILocator Header(string month) => _page.Locator($"[data-month='{month}'] [data-testid='month-select']");

    private Task ClickCheckboxAsync(Guid id) => Cell(id).ClickAsync(new LocatorClickOptions { Position = new Position { X = 20, Y = 20 } });

    private async Task<string> TextAsync(string testId) => (await _page.GetByTestId(testId).InnerTextAsync()).Trim();

    private Task<bool> CheckboxShownAsync(Guid id) =>
        Cell(id).EvaluateAsync<bool>("cell => getComputedStyle(cell, '::before').content !== 'none'");

    private Task<double> TopAsync(Guid id) => Cell(id).EvaluateAsync<double>("cell => cell.getBoundingClientRect().top");

    private async Task ShotAsync(string name)
    {
        await Task.Delay(250, _token); // the picture gets smaller in 0.1 s
        await _run.ScreenshotAsync(_page, $"{++_shot:D2}-{_size}-{name}.png");
    }

    // Where every photo and month title is on the page, and how high the page is.
    private Task<string> PlacesAsync() => _page.EvaluateAsync<string>(
        """
        () => [document.documentElement.scrollHeight, ...[...document.querySelectorAll('[data-asset], .month-label, .month-count, .month-header')].map(e => {
            const box = e.getBoundingClientRect();
            return [box.left, box.top + scrollY, e.matches('.month-header, [data-asset]') ? box.height : 0].map(n => n.toFixed(1)).join(',');
        })].join(' ')
        """);

    private async Task WatchDrawingAsync() => await _page.EvaluateAsync(
        """
        () => {
            window.plDrawn = 0;
            new MutationObserver(list => { window.plDrawn += list.filter(m => m.target.closest?.('.month-cells')).length; })
                .observe(document.querySelector('.timeline-grid'), { childList: true, subtree: true });
        }
        """);

    private Task<int> DrawnCellsAsync() => _page.EvaluateAsync<int>("() => window.plDrawn");

    private async Task WaitAsync(Func<Task<bool>> condition, string step, Func<Task<string>>? found = null)
    {
        var clock = Stopwatch.StartNew();
        var ok = await condition();
        while (!ok && clock.Elapsed < TimeSpan.FromSeconds(8))
        {
            await Task.Delay(50, _token);
            ok = await condition();
        }

        Check(ok, ok || found is null ? step : $"{step} (found: {await found()})");
    }

    private Task CountIsAsync(int count, string step) => WaitAsync(
        async () => await _page.GetByTestId("selection-count").CountAsync() == 1 && await TextAsync("selection-count") == $"{count} selected",
        $"{step}: \"{count} selected\"",
        async () => await _page.GetByTestId("selection-count").CountAsync() == 1 ? await TextAsync("selection-count") : "no bar");

    private Task BarGoneAsync(string step) => WaitAsync(async () => await _page.GetByTestId("selection-bar").CountAsync() == 0, step);

    private Task MessageIsAsync(string text, string step) => WaitAsync(
        async () => await _page.GetByTestId("undo-text").CountAsync() == 1 && await TextAsync("undo-text") == text,
        $"{step}: \"{text}\"",
        async () => await _page.GetByTestId("undo-text").CountAsync() == 1 ? await TextAsync("undo-text") : "no message");

    // The marks on the page are exactly these photos (of the ones that are loaded).
    private async Task SelectedAreAsync(IReadOnlyCollection<Guid> ids, string step)
    {
        var marks = await _page.EvaluateAsync<string[]>("() => [...document.querySelectorAll('[data-asset]')].filter(c => c.classList.contains('selected') && c.getAttribute('role') === 'checkbox' && c.getAttribute('aria-checked') === 'true').map(c => c.dataset.asset)");
        var either = await _page.EvaluateAsync<int>("() => document.querySelectorAll('.cell.selected, [data-asset][aria-checked=\"true\"]').length");
        var loaded = (await _page.EvaluateAsync<string[]>("() => [...document.querySelectorAll('[data-asset]')].map(c => c.dataset.asset)")).ToHashSet();
        var wanted = ids.Select(id => id.ToString("D")).Where(loaded.Contains).ToHashSet();
        Check(wanted.SetEquals(marks) && either == marks.Length, $"{step} ({marks.Length} marked, {wanted.Count} expected)");
    }

    // The page shows this month exactly as the server lists it: its count, and its loaded photos in the same order.
    private async Task SameMonthAsync(string month, int count, string step)
    {
        var ids = (await IdsAsync(month)).Select(id => id.ToString("D")).ToList();
        await WaitAsync(async () =>
        {
            var shown = await ShownAsync(month);
            var text = await _page.Locator($"[data-month='{month}'] [data-testid='month-count']").InnerTextAsync();
            return ids.Count == count && shown.Length > 0 && ids.Take(shown.Length).SequenceEqual(shown) && text.Contains(count == 1 ? "1 item" : $"{count} items", StringComparison.Ordinal);
        }, step, async () => $"the server has {ids.Count}, the page shows {(await ShownAsync(month)).Length}");
    }

    // What a screen reader gets from the browser (Chrome's accessibility tree) while one photo is selected.
    private async Task AccessibilityTreeAsync()
    {
        var cdp = await _page.Context.NewCDPSessionAsync(_page);
        var tree = AccessibilityTree.Parse((await cdp.SendAsync("Accessibility.getFullAXTree"))!.Value);
        Check(tree.Any(n => n is { Role: "region", Name: "Selection" }), "2 screen reader: the bar is a region with the name \"Selection\"");
        Check(tree.Any(n => n is { Role: "button", Name: "Cancel" }) && tree.Any(n => n is { Role: "button", Name: "Delete" }), "2 screen reader: the buttons are called Cancel and Delete");
        var photos = tree.Where(n => n.Role == "checkbox" && !n.Name.StartsWith("Select all of ", StringComparison.Ordinal)).ToList();
        Check(photos.Count > 1 && photos.Count(n => n.Checked == "true") == 1 && photos.All(n => n.Name.Length > 0),
            $"2 screen reader: every photo has a name and says if it is selected ({photos.Count} photos, for example \"{photos.FirstOrDefault(n => n.Checked == "true")?.Name}\")");
        Check(tree.Any(n => n is { Role: "checkbox", Name: "Select all of December 2025", Checked: "mixed" }), "2 screen reader: the month title is a checkbox, \"Select all of December 2025\", partly selected");
        Check(tree.Count(n => n.Role == "StaticText" && n.Name == "1 selected") == 1, "2 screen reader: the count is there once, not twice");
        await cdp.DetachAsync();
    }

    private Task<string[]> ShownAsync(string month) =>
        _page.EvaluateAsync<string[]>("month => [...document.querySelectorAll(`[data-month=\"${month}\"] [data-asset]`)].map(c => c.dataset.asset)", month);

    private Task<string[]> MonthsShownAsync() => _page.EvaluateAsync<string[]>("() => [...document.querySelectorAll('[data-month]')].map(m => m.dataset.month)");

    private Task<string> FocusedAsync() => _page.EvaluateAsync<string>(
        "() => document.activeElement?.dataset?.asset ? 'asset:' + document.activeElement.dataset.asset : document.activeElement?.dataset?.testid ?? document.activeElement?.tagName ?? ''");

    private async Task BigEnoughAsync(params string[] testIds)
    {
        foreach (var testId in testIds)
        {
            var box = (await _page.GetByTestId(testId).First.BoundingBoxAsync())!;
            Check(box.Width >= 43.9 && box.Height >= 43.9, $"{testId} is big enough for a finger ({box.Width:0} x {box.Height:0})");
        }
    }

    private async Task InsideAsync(params string[] testIds)
    {
        var width = _page.ViewportSize!.Width;
        foreach (var testId in testIds)
        {
            var element = _page.GetByTestId(testId);
            var box = (await element.BoundingBoxAsync())!;
            var cut = await element.EvaluateAsync<bool>("e => e.scrollWidth > e.clientWidth + 1 && getComputedStyle(e).display !== 'inline'");
            Check(box.X >= 0 && box.X + box.Width <= width + 0.5 && box.Y >= 0 && !cut, $"{testId} is completely on the screen ({box.X:0} to {box.X + box.Width:0} of {width} px)");
        }
    }
}
