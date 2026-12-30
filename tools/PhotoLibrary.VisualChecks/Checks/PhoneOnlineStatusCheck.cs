using System.Diagnostics;
using System.Net.Http.Json;
using ImageMagick;
using Microsoft.Playwright;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.VisualChecks.Phone;
using PhotoLibrary.VisualChecks.Accounts;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 3.4d: "Server is on" / "Server is off · last seen 18:42" in the Android app, on the real phone. The owner's laptop is off most
/// of the time, so "off" must look calm, turn on within about 30 s, and turn back by itself.
/// <para>
/// Setup: its own small NEW library (<c>.devdata</c> is never opened, and the dev server does not need to run): made-up pictures
/// (7 in different months, 120 tiny ones in one month so that the months below it are far from the screen and are not loaded
/// at the start) uploaded over tus to a <see cref="CopyServer"/>. The phone reaches it over the USB cable (<c>adb reverse</c>), so
/// the check can stop the server, start it again at the SAME address, and point the link at a <see cref="SilentServer"/> (the
/// "laptop is gone" case: it accepts and never answers). Every tap is a real <c>adb input tap</c>; the page is read through the
/// WebView's debug link (Playwright). The phone's Wi-Fi is not switched (decision Q6 of the plan).
/// </para>
/// <para>
/// Steps: 1 connect and log in, chip "Server is on" on the three tabs, Settings' "Your storage" matches <c>server/status</c> called
/// from this computer; 2 server stopped: chip off with the last-seen time within 35 s, the loaded grid stays, thumbnails that are
/// asked for cannot load, a month that cannot load shows the calm text, no red box; 3 server back: chip on with no tap, the failed
/// month and the empty thumbnails load by themselves; 4 silent server: off, and the app gives up after its 3 s limit; 5 fresh start
/// while off: the calm box with the SAVED last-seen time, the grid fills by itself when the server is back; 6 Home key for 70 s:
/// not one <c>server/info</c> request meanwhile, and one at once when the app comes back; 7 Trash and Settings while off, a tap on the
/// chip; 8 no console errors, no Blazor error bar.
/// </para>
/// The one console line that is allowed is the WebView's "Failed to load resource ... 502" while the server is off (the app's file
/// proxy answers 502 when it cannot reach the server). At the end: no reverse link, saved settings deleted, stay-awake and Do Not
/// Disturb put back, temp folder deleted.
/// </summary>
public sealed class PhoneOnlineStatusCheck : IVisualCheck
{
    private const string ServerName = "Status PC";
    private const int FillerCount = 120;
    private const int FillerSide = 48;

    // The months of the made-up library (newest first on the screen). The filler month is tall (120 items), so the four months
    // under it are far away from the screen at the start and are not loaded.
    private static readonly (int Year, int Month)[] SinglePhotoMonths = [(2025, 7), (2025, 6), (2025, 5), (2025, 2), (2025, 1), (2024, 12), (2024, 11)];
    private static readonly (int Year, int Month) FillerMonth = (2025, 3);

    public string Name => "3.4";

    public string Description =>
        "The Android app on the phone: \"Server is on\" / \"Server is off\", off within 30 s, back by itself, silent server, fresh start while off, background, tap on the chip";

    public bool NeedsLogin => false;

    private CheckRun _run = null!;
    private PhoneDriver _d = null!;
    private PhoneApp _app = null!;
    private Adb _adb = null!;
    private DevCredentials _credentials = null!;
    private CancellationToken _token;
    private string _repoRoot = "";
    private StorageCopy? _copy;
    private CopyServer? _server;
    private SilentServer? _silent;
    private int _phonePort;
    private int _expectedItems;

    // Every console error / warning of the app's page, with its time; and the times when the server is off (502 lines are allowed then).
    private readonly List<(DateTime Time, string Type, string Text)> _problems = [];
    private readonly List<(DateTime From, DateTime To)> _offWindows = [];

    public async Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken)
    {
        if (!DevCredentials.TryRead(DevCredentials.ReadFromEnvironment, out var credentials, out var credentialsError))
        {
            throw new VisualCheckException(credentialsError);
        }

        _run = run;
        _credentials = credentials!;
        _token = cancellationToken;
        _repoRoot = TempServer.FindRepoRoot(AppContext.BaseDirectory);

        var leftovers = StorageCopy.DeleteLeftovers(StorageCopy.DefaultParent);
        if (leftovers > 0)
        {
            run.Note($"deleted {leftovers} leftover temp folder(s) of an earlier run that crashed");
        }

        _adb = await Adb.ConnectAsync(Environment.GetEnvironmentVariable("ANDROID_HOME"), run.Device, cancellationToken);
        _app = new PhoneApp(_adb);
        run.Check(true, $"One phone is connected ({_adb.Serial})");
        await PhoneAppCheck.WakeAndCheckUnlockedAsync(run, _adb, cancellationToken);
        _d = new PhoneDriver(run, _adb, _app, _credentials, cancellationToken);

        string? oldStayAwake = null;
        string? oldDnd = null;
        try
        {
            await PrepareLibraryAsync();

            var (installed, tail) = await PhoneApp.InstallAsync(_repoRoot, _adb, cancellationToken);
            run.Check(installed, "The app builds and installs on the phone (dotnet build -t:Install)");
            if (!installed)
            {
                run.Note(tail);
                return;
            }

            oldStayAwake = await _app.StayAwakeSettingAsync(cancellationToken);
            await _app.KeepScreenOnWhilePluggedInAsync(cancellationToken);
            oldDnd = await _app.DoNotDisturbModeAsync(cancellationToken);
            await _app.BlockNotificationsAsync(cancellationToken);
            run.Note("the screen is kept on and Do Not Disturb is on (the old settings are put back at the end)");
            await PhoneAppCheck.WakeAndCheckUnlockedAsync(run, _adb, cancellationToken);

            try
            {
                await FlowAsync();
            }
            catch (Exception ex) when (ex is VisualCheckException or PlaywrightException or TimeoutException)
            {
                // One step that cannot go on must not hide the clean-up and the closing checks.
                run.Check(false, $"The check could not go on: {ex.Message.Split('\n')[0]}");
                if (_d.HasPage)
                {
                    await _d.ShotAsync("stopped");
                }
            }
        }
        finally
        {
            await CleanUpAsync(oldStayAwake, oldDnd);
        }

        ReportConsole();
        run.Check(StorageCopy.FindLeftovers(StorageCopy.DefaultParent).Count == 0, "No temp copy is left behind");
    }

    // =====================================================================================================================
    // the small library
    // =====================================================================================================================

    private async Task PrepareLibraryAsync()
    {
        var run = _run;
        _copy = StorageCopy.CreateEmpty(StorageCopy.DefaultParent, StorageCopy.PrefixOfCheck34);
        _server = await CopyServer.StartAsync(_repoRoot, _copy, [], _token);
        _phonePort = _server.Address.Port; // the phone's address stays "127.0.0.1:<this>" for the whole run, whatever PC port the server has

        using (var setupHttp = new HttpClient { BaseAddress = _server.Address })
        {
            await CheckAccounts.SetUpAsync(setupHttp, _credentials, ServerName, _token);
            run.Check(true, "The check's own server is set up: an admin and the dev user as a member, made by an invite (a small new library, nothing from .devdata)");
        }

        // Made-up pictures: each has its own colour, so each is a different file; the date goes in the upload (the "modified" date).
        var folder = Directory.CreateDirectory(Path.Combine(_copy.Folder, "pictures")).FullName;
        var files = new List<(string Path, DateTime Taken)>();
        var index = 0;
        foreach (var (year, month) in SinglePhotoMonths)
        {
            files.Add((MakePicture(folder, index++, 480, 360), new DateTime(year, month, 15, 12, 0, 0, DateTimeKind.Utc)));
        }

        for (var i = 0; i < FillerCount; i++)
        {
            files.Add((MakePicture(folder, index++, FillerSide, FillerSide), new DateTime(FillerMonth.Year, FillerMonth.Month, 1 + i % 28, 8 + i / 28, i % 60, 0, DateTimeKind.Utc)));
        }

        _expectedItems = files.Count;

        using var http = new HttpClient { BaseAddress = _server.Address, Timeout = TimeSpan.FromMinutes(5) };
        var api = await DevApi.LoginAsync(http, _credentials, _token);
        foreach (var (path, taken) in files)
        {
            await TusUpload.UploadAsync(http, path, taken, _token);
        }

        // Wait until every picture has its thumbnails.
        var stopAt = DateTime.UtcNow.AddSeconds(120);
        var ready = 0;
        while (DateTime.UtcNow < stopAt)
        {
            ready = 0;
            foreach (var month in await api.GetMonthsAsync(_token))
            {
                ready += (await api.GetMonthAsync(month, _token)).Count(item => item.ThumbStatus == "Ready");
            }

            if (ready == _expectedItems)
            {
                break;
            }

            await Task.Delay(1000, _token);
        }

        run.Check(ready == _expectedItems, $"The library has {ready} of {_expectedItems} pictures with thumbnails ({SinglePhotoMonths.Length} months with one picture, one month with {FillerCount} tiny ones)");
        await _d.LinkAsync(_phonePort, _server.Address.Port);
        run.Check(true, $"The phone reaches the server over the USB cable (adb reverse): phone 127.0.0.1:{_phonePort} to this computer's port {_server.Address.Port}");
    }

    private static string MakePicture(string folder, int index, int width, int height)
    {
        var (r, g, b) = OnlineStatusRules.PictureColor(index);
        using var image = new MagickImage(new MagickColor(r, g, b), (uint)width, (uint)height);
        image.Quality = 80;
        var file = Path.Combine(folder, $"Picture-{index:D3}.jpg");
        image.Write(file, MagickFormat.Jpeg);
        return file;
    }

    // =====================================================================================================================
    // the flow
    // =====================================================================================================================

    private async Task FlowAsync()
    {
        var d = _d;
        var run = _run;

        // ---- 1. server on: connect, log in, the chip says on (Photos, Trash, Settings) ----
        run.Note("---- 1. server on ----");
        await d.StopAndClearAsync();
        await d.StartAppAsync();
        HookPage();
        run.Check(await d.WaitAsync("connect-title"), "1. A first start shows Connect");
        await d.TypeAsync("[data-testid=server-address]", $"127.0.0.1:{_phonePort}");
        await d.TapAsync("[data-testid=connect-button]");
        run.Check(await d.WaitAsync("server-name"), "1. Connect leads to Login");
        await d.LogInAsync();
        var inApp = await d.WaitAsync("tab-photos", 30);
        await d.CloseOtherWindowAsync("1");
        run.Check(inApp, "1. Login opens Photos");
        await d.WaitConditionAsync("document.querySelectorAll('[data-testid=month]').length > 0", TimeSpan.FromSeconds(30));
        var onSeconds = await WaitChipAsync("on", 10);
        var chip = await ChipAsync();
        run.Check(onSeconds is not null && chip?.Text == "Server is on", $"1. Photos: the chip says \"Server is on\" (after {onSeconds:0.0} s; says \"{chip?.Text}\")");
        var months = await MonthCountAsync();
        run.Check(months == SinglePhotoMonths.Length + 1, $"1. The grid lists {months} months ({SinglePhotoMonths.Length + 1} expected)");
        var farNotLoaded = await Page.EvaluateAsync<bool>("() => { const all = [...document.querySelectorAll('[data-testid=month]')]; const last = all[all.length - 1]; return !!last && last.querySelector('[data-testid=cell]') === null; }");
        run.Check(farNotLoaded, "1. The last month (far under the tall one) is not loaded yet");
        await d.ShotAsync("1-photos-on");

        await d.OpenTabAsync("trash");
        run.Check(await WaitChipAsync("on", 10) is not null, "1. Trash: the chip says \"Server is on\"");
        await d.ShotAsync("1-trash-on");
        await d.OpenTabAsync("settings");
        await d.WaitAsync("home-user");
        run.Check(await WaitChipAsync("on", 10) is not null, "1. Settings: the chip says \"Server is on\"");
        await CheckStorageAsync();
        await d.ShotAsync("1-settings-on");
        await d.OpenTabAsync("photos");
        // Wait until the pictures at the top are really on the screen: step 2 must show that a LOADED grid stays when the server stops.
        var picturesShown = await d.WaitConditionAsync(
            "(() => { const imgs = [...document.querySelectorAll('.timeline-grid img')]; return imgs.length >= 6 && imgs.slice(0, 6).every(i => i.complete && i.naturalWidth > 0); })()",
            TimeSpan.FromSeconds(30));
        // A slower phone (the Oppo's Debug app) is still loading dozens of pictures when the first six are there: stopping the server in the
        // middle of that makes pictures fail and keeps the phone busy, which is not what step 2 wants to look at. Wait until the grid is at rest.
        await WaitPicturesAtRestAsync();
        run.Note($"thumbnails when the grid is at rest: {await ImageStatsAsync()}");
        var cellsBefore = await CellCountAsync();
        run.Check(picturesShown && cellsBefore > 0, $"1. The pictures at the top of the grid are loaded ({cellsBefore} cells loaded in {await MonthCountAsync()} months)");
        await AssertNoRedAsync("1");

        // ---- 2. server stopped (refused) ----
        run.Note("---- 2. server stopped ----");
        run.Note($"thumbnails when the server is stopped: {await ImageStatsAsync()}");
        await StopServerAsync();
        var offSeconds = await WaitChipAsync("off", 45);
        chip = await ChipAsync();
        run.Check(offSeconds is not null && offSeconds <= 35, $"2. The chip turns off within 35 s (took {offSeconds:0.0} s after the server stopped)");
        run.Check(chip is not null && OnlineStatusRules.IsOffTextWithTimeToday(chip.Text), $"2. Chip text: \"{chip?.Text}\"");
        run.Check(chip is not null && OnlineStatusRules.ClockIsNear(chip.Text, DateTime.Now, 3), "2. The last-seen time is the time of today's clock (within 3 minutes)");
        var cellsAfter = await CellCountAsync();
        run.Check(await MonthCountAsync() == months && cellsAfter == cellsBefore, $"2. The loaded grid stays ({cellsAfter} of {cellsBefore} cells are still there, {await MonthCountAsync()} months)");
        await AssertNoRedAsync("2 grid");
        await d.ShotAsync("2-photos-off");

        // Six thumbnails are asked for AGAIN with a new address (the same address would come from the WebView's own cache and never
        // reach the server). The server is off, so they fail and stay empty: step 3 must show that they load again by themselves.
        // Only THESE six are counted (data-again). Other thumbnails of the grid may have failed too while the server was stopping (a phone
        // that loads pictures more slowly still had some on their way): that is fine and is reported; step 3 then demands that NONE of the
        // empty pictures of the whole grid stays empty. (Counting every empty picture made a slower phone end the wait at once.)
        run.Note($"thumbnails before the six are asked again: {await ImageStatsAsync()}");
        await Page.EvaluateAsync("() => { let n = 0; for (const img of [...document.querySelectorAll('.timeline-grid img')].slice(0, 6)) { img.dataset.again = '1'; img.setAttribute('src', img.getAttribute('src') + '&again=' + (++n)); } }");
        var failClock = Stopwatch.StartNew();
        while (failClock.Elapsed < TimeSpan.FromSeconds(30) && await BrokenAskedAgainAsync() < 6)
        {
            await Task.Delay(500, _token);
        }

        var brokenWhileOff = await BrokenAskedAgainAsync();
        run.Check(brokenWhileOff == 6, $"2. While the server is off, 6 thumbnails that are asked for cannot load ({brokenWhileOff} empty after {failClock.Elapsed.TotalSeconds:0.0} s)");
        if (brokenWhileOff != 6)
        {
            // What the six pictures look like to the page (to find out why they did not fail).
            var details = await Page.EvaluateAsync<string>("() => JSON.stringify([...document.querySelectorAll('.timeline-grid img')].slice(0, 6).map(i => ({ complete: i.complete, w: i.naturalWidth, src: i.getAttribute('src').slice(-40), current: i.currentSrc.slice(-40), top: Math.round(i.getBoundingClientRect().top) })))");
            run.Note($"the six pictures: {details}; scrollY {await _d.ScrollYAsync():0}");
        }

        // Scroll down to the months that were not loaded: their request fails, and they say so calmly.
        await Page.EvaluateAsync("() => window.scrollTo(0, document.documentElement.scrollHeight)");
        var calmText = await d.WaitConditionAsync("document.querySelector('[data-testid=month-error-text]') !== null", TimeSpan.FromSeconds(20));
        var calmWords = await TryTextAsync("month-error-text");
        run.Check(calmText && calmWords is not null && calmWords.Contains("Your server is off", StringComparison.Ordinal), $"2. A month that cannot load says it calmly: \"{calmWords}\"");
        await AssertNoRedAsync("2 far month");

        // The calm box has a "Try again" button. A month with one item is only one row high: the button must still be whole
        // (not cut off by the grey block around it), for every month that shows the box, whatever its height.
        var boxes = await Page.EvaluateAsync<string>(@"() => {
            const rows = [...document.querySelectorAll('[data-testid=month-error-text]')].map(t => {
                const box = t.parentElement, block = box.parentElement, button = box.querySelector('button');
                const b = button.getBoundingClientRect(), g = block.getBoundingClientRect();
                const whole = b.height > 0 && b.top >= g.top - 0.5 && b.bottom <= g.bottom + 0.5 && b.left >= g.left - 0.5 && b.right <= g.right + 0.5;
                return { whole, block: Math.round(g.height), button: Math.round(b.height) };
            });
            return JSON.stringify(rows);
        }");
        var boxRows = System.Text.Json.JsonDocument.Parse(boxes).RootElement.EnumerateArray().ToList();
        var cutOff = boxRows.Count(r => !r.GetProperty("whole").GetBoolean());
        run.Check(boxRows.Count > 0 && cutOff == 0, $"2. The \"Try again\" button is whole (not cut off) in all {boxRows.Count} months that show the calm box ({cutOff} cut off): {boxes}");
        await d.ShotAsync("2-far-month-calm");

        // ---- 3. server back: no tap ----
        run.Note("---- 3. server back ----");
        await StartServerAsync();
        var backSeconds = await WaitChipAsync("on", 45);
        run.Check(backSeconds is not null && backSeconds <= 35, $"3. The chip turns on again with no tap within 35 s (took {backSeconds:0.0} s after the server answered)");
        BackOn();
        var loaded = await d.WaitConditionAsync(
            "(() => { const all = [...document.querySelectorAll('[data-testid=month]')]; const last = all[all.length - 1]; return !!last && last.querySelector('[data-testid=cell]') !== null && document.querySelector('[data-testid=month-error-text]') === null; })()",
            TimeSpan.FromSeconds(30));
        run.Check(loaded, "3. The month that could not load loads by itself (no tap), the calm text is gone");
        var brokenClock = Stopwatch.StartNew();
        while (brokenClock.Elapsed < TimeSpan.FromSeconds(30) && await BrokenImagesAsync() > 0)
        {
            await Task.Delay(1000, _token);
        }

        var broken = await BrokenImagesAsync();
        run.Check(broken == 0, $"3. No thumbnail stays empty on the grid after the server is back (looked for {brokenClock.Elapsed.TotalSeconds:0} s; {broken} empty)");
        await d.ShotAsync("3-photos-back");
        await AssertNoRedAsync("3");

        // PL_CHECK_34_UNTIL_STEP3=1 stops here (only while hunting a failure of steps 1 to 3; a formal run has every step).
        if (Environment.GetEnvironmentVariable("PL_CHECK_34_UNTIL_STEP3") == "1")
        {
            run.Note("stopped after step 3 (PL_CHECK_34_UNTIL_STEP3 is set): this is NOT a formal run");
            return;
        }

        // ---- 4. silent server: it accepts and never answers (the laptop is gone) ----
        // The link goes to the silent listener FIRST, then the real server is stopped: a connection that the app kept open to the real
        // server dies with it, and every new connection reaches the silent listener (without this, the app would go on talking to the
        // real server through its old connection).
        run.Note("---- 4. silent server (the laptop is gone) ----");
        _silent = SilentServer.Start();
        await _d.LinkAsync(_phonePort, _silent.Port);
        await StopServerAsync();
        var silentOff = await WaitChipAsync("off", 50);
        run.Check(silentOff is not null && silentOff <= 40, $"4. Server gone and the link leads to a listener that never answers: the chip turns off ({silentOff:0.0} s)");
        await AssertNoRedAsync("4");

        // A tap on the chip makes the app ask again, over a NEW connection that reaches the silent listener: it must give up after its
        // own limit of 3 s and close the connection (the listener sees the close).
        var connectionsBefore = _silent.Connections.Count;
        await d.TapAsync("[data-testid=server-chip]");
        var silentWatch = Stopwatch.StartNew();
        while (silentWatch.Elapsed < TimeSpan.FromSeconds(12) && _silent.Connections.Skip(connectionsBefore).All(c => c.Closed is null))
        {
            await Task.Delay(200, _token);
        }

        var question = _silent.Connections.Skip(connectionsBefore).FirstOrDefault(c => c.Closed is not null);
        var waited = question.Closed is null ? double.NaN : (question.Closed.Value - question.Accepted).TotalSeconds;
        run.Check(question.Closed is not null && waited is >= 2.5 and <= 4.5, $"4. The app waited {waited:0.0} s for the silent server and then gave up (its limit is 3 s); {_silent.Connections.Count} connection(s) reached the listener in all");
        run.Check((await ChipAsync())?.Status == "off", "4. The chip stays off");
        await d.ShotAsync("4-silent-off");

        await StartServerAsync(); // the link leads to the real server again
        var silentBack = await WaitChipAsync("on", 45);
        run.Check(silentBack is not null && silentBack <= 35, $"4. The server is reachable again: the chip turns on within 35 s (took {silentBack:0.0} s)");
        BackOn();
        await _silent.DisposeAsync();
        _silent = null;

        // ---- 5. fresh start while off ----
        run.Note("---- 5. fresh start while the server is off ----");
        await StopServerAsync();
        await d.RestartAppAsync(); // stops the app, starts it like a launcher tap
        HookPage();
        run.Check(await d.WaitAsync("tab-photos", 30), "5. The app starts on Photos while the server is off (still logged in)");
        var boxShown = await d.WaitConditionAsync("document.querySelector('[data-testid=server-off-box]') !== null", TimeSpan.FromSeconds(20));
        var lastSeen = await TryTextAsync("server-off-last-seen");
        chip = await ChipAsync();
        run.Check(boxShown && chip?.Status == "off", $"5. The calm box and the grey chip are there at the start (chip \"{chip?.Text}\")");
        run.Check(lastSeen is not null && OnlineStatusRules.ClockIsNear(lastSeen, DateTime.Now, 3), $"5. The box shows the SAVED last-seen time, from before the app was stopped: \"{lastSeen}\"");
        run.Note($"calm box: \"{await TryTextAsync("server-off-text")}\"");
        await AssertNoRedAsync("5");
        await d.ShotAsync("5-fresh-start-off");
        await StartServerAsync();
        var filledByItself = await d.WaitConditionAsync("document.querySelectorAll('[data-testid=month]').length > 0", TimeSpan.FromSeconds(45));
        run.Check(filledByItself && !await d.ExistsAsync("server-off-box"), "5. The server is back: the grid fills by itself, the calm box is gone");
        await WaitChipAsync("on", 10);
        BackOn();
        await d.ShotAsync("5-fresh-start-back");

        // ---- 6. background ----
        run.Note("---- 6. the app in the background: Home key for 70 s ----");
        await Task.Delay(3000, _token);
        var infoBefore = InfoRequests();
        await _app.PressHomeAsync(_token);
        await Task.Delay(70_000, _token);
        var during = InfoRequests() - infoBefore;
        run.Check(during == 0, $"6. The server's log shows no server/info request while the app was in the background ({during} in 70 s)");
        await _app.StartAsync(_token);
        var resumed = Stopwatch.StartNew();
        while (InfoRequests() == infoBefore && resumed.Elapsed < TimeSpan.FromSeconds(15))
        {
            await Task.Delay(200, _token);
        }

        run.Check(InfoRequests() > infoBefore && resumed.Elapsed < TimeSpan.FromSeconds(5), $"6. Coming back asks the server at once ({resumed.Elapsed.TotalSeconds:0.0} s after the app was opened; the timer would take up to 30 s)");
        await d.ReconnectViewAsync();
        HookPage();
        run.Check(await WaitChipAsync("on", 10) is not null, "6. The chip says \"Server is on\" after coming back");
        await d.ShotAsync("6-back-from-background");

        // ---- 7. Trash and Settings while off, and a tap on the chip ----
        run.Note("---- 7. Trash and Settings while off, tap on the chip ----");
        await StopServerAsync();
        await WaitChipAsync("off", 45);
        await d.OpenTabAsync("trash");
        await d.WaitConditionAsync("document.querySelector('[data-testid=server-off-box]') !== null", TimeSpan.FromSeconds(15));
        run.Check(await d.ExistsAsync("server-off-box") && !await d.ExistsAsync("trash-load-error"), "7. Trash while off: the calm box, no red error box");
        await AssertNoRedAsync("7 trash");
        await d.ShotAsync("7-trash-off");
        await d.OpenTabAsync("settings");
        run.Check(await d.ExistsAsync("home-offline") && !await d.ExistsAsync("home-storage"), "7. Settings while off: calm text, no storage numbers");
        var settingsStatus = await TryTextAsync("home-status");
        run.Check(settingsStatus is not null && settingsStatus.StartsWith("Server is off", StringComparison.Ordinal), $"7. Settings says it: \"{settingsStatus}\"");
        await AssertNoRedAsync("7 settings");
        await d.ShotAsync("7-settings-off");
        await d.OpenTabAsync("photos");
        await d.WaitConditionAsync("document.querySelector('[data-testid=server-off-box]') !== null", TimeSpan.FromSeconds(15));
        run.Check(await d.ExistsAsync("server-off-box"), "7. Photos opened again while off: the calm box");

        await _adb.RunAsync(["shell", "cmd", "statusbar", "collapse"], _token);
        await d.TapAsync("[data-testid=server-chip]");
        await Task.Delay(4000, _token);
        run.Check((await ChipAsync())?.Status == "off", "7. A tap on the chip while the server is off: it stays off");
        await StartServerAsync();
        var infoBeforeTap = InfoRequests();
        await d.TapAsync("[data-testid=server-chip]");
        var tapClock = Stopwatch.StartNew();
        var tapped = await WaitChipAsync("on", 10);
        run.Check(tapped is not null && tapClock.Elapsed < TimeSpan.FromSeconds(8), $"7. A tap right after the server is back shows \"Server is on\" at once ({tapClock.Elapsed.TotalSeconds:0.0} s after the tap)");
        run.Check(InfoRequests() > infoBeforeTap, "7. The tap made the app ask the server (a server/info request is in the log)");
        BackOn();
        await d.WaitConditionAsync("document.querySelectorAll('[data-testid=month]').length > 0", TimeSpan.FromSeconds(30));
        await d.ShotAsync("7-after-tap");

        // ---- 9. library not found (task 4.2c) ----
        await LibraryNotFoundStepAsync();

        // ---- 8. no Blazor error bar ----
        run.Note("---- 8. the end ----");
        await AssertNoRedAsync("8");
    }

    // ---- 9. the server's library folder is gone ("the disk is unplugged"): the server is in "library not found" mode ----
    // The phone must say "Server is off" (calm), never "different server", never ask for a login, and be back by itself when the folder
    // is back. The library folder of the check's own small server is renamed away and back (a temp folder, never .devdata).
    private async Task LibraryNotFoundStepAsync()
    {
        var run = _run;
        var d = _d;
        var copy = _copy!;
        run.Note("---- 9. library not found (the library folder is renamed away, then back) ----");

        var markerFile = Path.Combine(copy.StorageRoot, "photolibrary-library.json");
        string? libraryId = null;
        if (File.Exists(markerFile))
        {
            using var marker = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(markerFile, _token));
            libraryId = marker.RootElement.GetProperty("libraryId").GetString();
        }

        run.Check(libraryId is { Length: 32 }, $"9. The check's library has its marker file with a library id (the server wrote it at its first start; {(libraryId is null ? "no marker" : "id found")})");
        if (libraryId is null)
        {
            return;
        }

        var away = copy.StorageRoot + "-away";
        await StopServerAsync();
        Directory.Move(copy.StorageRoot, away);
        try
        {
            // The recheck is every 3 s here (the default is 30 s), so the check does not wait for long.
            _server = await CopyServer.StartAsync(_repoRoot, copy, ["--LibraryRecheckSeconds", "3"], _token, libraryId, acceptLibraryNotFound: true);
            await d.LinkAsync(_phonePort, _server.Address.Port);
            using var http = new HttpClient { BaseAddress = _server.Address };
            using var info = await http.GetAsync("api/v1/server/info", _token);
            run.Check(info.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable, $"9. The server is in \"library not found\" mode: server/info answers 503 (answers {(int)info.StatusCode})");
            run.Check(!Directory.Exists(copy.StorageRoot), "9. The server did not create the missing library folder");

            // The phone, already open: the chip goes grey with the calm words, the app stays on Photos and asks for no login.
            var offSeconds = await WaitChipAsync("off", 50);
            var chip = await ChipAsync();
            run.Check(offSeconds is not null && offSeconds <= 40, $"9. The phone's chip turns off within 40 s while the library is not found (took {offSeconds:0.0} s; says \"{chip?.Text}\")");
            run.Check(chip is not null && chip.Text.StartsWith("Server is off", StringComparison.Ordinal), $"9. The chip says \"Server is off\", not \"different server\": \"{chip?.Text}\"");
            run.Check(!await OnConnectOrLoginAsync() && await d.ExistsAsync("tab-photos"), "9. The app stays on Photos: no Connect screen, no Login screen, no \"different server\" question");
            await AssertNoRedAsync("9 off");
            await d.ShotAsync("9-library-not-found");

            // A tap on the chip asks again: it must still be calm.
            await d.TapAsync("[data-testid=server-chip]");
            await Task.Delay(4000, _token);
            run.Check((await ChipAsync())?.Status == "off" && !await OnConnectOrLoginAsync(), "9. A tap on the chip: still off, still no login or Connect screen");

            // A fresh start of the app while the library is not found: the same calm box with the SAVED last-seen time.
            await d.RestartAppAsync();
            HookPage();
            run.Check(await d.WaitAsync("tab-photos", 30), "9. A fresh start of the app while the library is not found opens Photos (still logged in)");
            var boxShown = await d.WaitConditionAsync("document.querySelector('[data-testid=server-off-box]') !== null", TimeSpan.FromSeconds(20));
            var words = await TryTextAsync("server-off-text");
            run.Check(boxShown && !await OnConnectOrLoginAsync(), $"9. Fresh start: the calm box is shown, no Connect or Login screen (\"{words}\")");
            run.Check(!(await Page.EvaluateAsync<string>("() => document.body.innerText")).Contains("different server", StringComparison.OrdinalIgnoreCase), "9. Fresh start: the page does not say \"different server\"");
            await AssertNoRedAsync("9 fresh start");
            await d.ShotAsync("9-fresh-start-library-not-found");
        }
        finally
        {
            // Whatever happened above: the library goes back where the server looks for it.
            if (Directory.Exists(away) && !Directory.Exists(copy.StorageRoot))
            {
                Directory.Move(away, copy.StorageRoot);
            }
        }

        // The folder is back: the SAME server process notices (every 3 s) and opens the library; the phone is on again with no tap.
        var backClock = Stopwatch.StartNew();
        run.Note("the library folder is back where the server looks for it");
        var backOn = await WaitChipAsync("on", 60);
        run.Check(backOn is not null && backOn <= 45, $"9. The library is back: the chip turns on again with no tap within 45 s (took {backOn:0.0} s)");
        BackOn();
        var gridBack = await d.WaitConditionAsync("document.querySelectorAll('[data-testid=month]').length > 0", TimeSpan.FromSeconds(45));
        run.Check(gridBack && !await d.ExistsAsync("server-off-box"), "9. The grid fills by itself, the calm box is gone");
        run.Check(!await OnConnectOrLoginAsync(), "9. No new login was asked: the phone's login is still good");
        using (var http = new HttpClient { BaseAddress = _server!.Address })
        {
            using var info = await http.GetAsync("api/v1/server/info", _token);
            run.Check(info.IsSuccessStatusCode, $"9. server/info answers 200 again at the same address (took {backClock.Elapsed.TotalSeconds:0} s from the move back)");
        }

        foreach (var line in _server.ReadLog().Where(l => l.Contains("ibrary", StringComparison.Ordinal)).Take(6))
        {
            run.Note($"server log: {line.Trim()}");
        }

        await AssertNoRedAsync("9 back");
        await d.ShotAsync("9-library-back");
    }

    private Task<bool> OnConnectOrLoginAsync() =>
        Page.EvaluateAsync<bool>("() => document.querySelector('[data-testid=connect-title], [data-testid=login-notice], input[type=password]') !== null");

    private async Task CheckStorageAsync()
    {
        var run = _run;
        var shown = await WaitTextAsync("home-storage-used", 10);
        using var http = new HttpClient { BaseAddress = _server!.Address };
        await DevApi.LoginAsync(http, _credentials, _token);
        var status = await http.GetFromJsonAsync<ServerStatusResponse>("api/v1/server/status", _token)
            ?? throw new VisualCheckException("server/status gave no answer.");
        var usedGb = status.UserUsedBytes / 1073741824.0;
        var maxMb = status.MaxUploadSizeBytes / 1048576;
        run.Note($"server/status from this computer: used {usedGb:0.000} GB, limit {status.UserQuotaBytes?.ToString() ?? "none"}, largest file {maxMb:N0} MB");
        var used = shown is null ? null : OnlineStatusRules.ReadUsedGb(shown);
        run.Check(used is not null && Math.Abs(used.Value - usedGb) <= Math.Max(0.001, usedGb * 0.05), $"1. Settings' \"Your storage\" shows what server/status tells: \"{shown}\"");
        run.Check(status.UserQuotaBytes is null && await _d.ExistsAsync("home-storage-no-limit") && !await _d.ExistsAsync("home-storage-bar"),
            "1. A person without a limit sees \"No limit\" and no bar");
        var largest = OnlineStatusRules.ReadLargestFileMb(await WaitTextAsync("home-largest-file", 10) ?? "");
        run.Check(largest == maxMb, "1. Settings' largest file is the one server/status tells");
    }

    // =====================================================================================================================
    // the server of this check
    // =====================================================================================================================

    private async Task StopServerAsync()
    {
        GoingOff();
        await _server!.StopKeepingCopyAsync();
        _run.Check(_server.ProcessGone && _server.PortFree, "The server is stopped (nothing answers on its port)");
    }

    // A new server process on the same library, and the phone's same address now leads to its new port.
    private async Task StartServerAsync()
    {
        var clock = Stopwatch.StartNew();
        _server = await CopyServer.StartAsync(_repoRoot, _copy!, [], _token);
        await _d.LinkAsync(_phonePort, _server.Address.Port);
        _run.Note($"the server is back at the same address (it answered {clock.Elapsed.TotalSeconds:0.0} s after it was started)");
    }

    private int InfoRequests() => OnlineStatusRules.CountInfoRequests(_server!.ReadLog());

    // ---- the console: only the 502 of a failed picture is allowed, and only while the server is off ----

    private void GoingOff()
    {
        if (_offWindows.Count == 0 || _offWindows[^1].To != DateTime.MaxValue)
        {
            _offWindows.Add((DateTime.UtcNow, DateTime.MaxValue));
        }
    }

    // The chip is on again. A request that was on its way can still fail a little later (the app tries three times, 3 s each).
    private void BackOn()
    {
        if (_offWindows.Count > 0 && _offWindows[^1].To == DateTime.MaxValue)
        {
            _offWindows[^1] = (_offWindows[^1].From, DateTime.UtcNow.AddSeconds(25));
        }
    }

    private void HookPage()
    {
        _d.Page.Console += (_, message) =>
        {
            if (message.Type is "error" or "warning")
            {
                lock (_problems)
                {
                    _problems.Add((DateTime.UtcNow, message.Type, message.Text));
                }
            }
        };
    }

    private void ReportConsole()
    {
        List<(DateTime Time, string Type, string Text)> all;
        lock (_problems)
        {
            all = [.. _problems];
        }

        var allowed = all.Where(p => OnlineStatusRules.IsExpectedWhileOff(p.Text) && _offWindows.Any(w => p.Time >= w.From && p.Time <= w.To)).ToList();
        var others = all.Except(allowed).ToList();
        _run.Note($"console: {allowed.Count} expected \"502\" line(s) while the server was off, {others.Count} other error/warning line(s)");
        foreach (var problem in others.Select(p => $"{p.Type}: {p.Text}").Distinct())
        {
            _run.Note($"console: {problem}");
        }

        _run.Check(others.Count == 0, "8. No console errors or warnings in the app's page (apart from the expected 502 lines while the server is off)");
    }

    // =====================================================================================================================
    // reading the page
    // =====================================================================================================================

    private IPage Page => _d.Page;

    private sealed record ChipState(string Status, string Text);

    private async Task<ChipState?> ChipAsync()
    {
        var pair = await Page.EvaluateAsync<string[]?>("() => { const c = document.querySelector('[data-testid=server-chip]'); return c ? [c.dataset.status, c.innerText.trim()] : null; }");
        return pair is null ? null : new ChipState(pair[0], pair[1]);
    }

    // Seconds until the chip has the status (the page is read twice a second), or null.
    private async Task<double?> WaitChipAsync(string status, int seconds)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(seconds))
        {
            if ((await ChipAsync())?.Status == status)
            {
                return clock.Elapsed.TotalSeconds;
            }

            await Task.Delay(500, _token);
        }

        return null;
    }

    private async Task AssertNoRedAsync(string where)
    {
        var red = await Page.EvaluateAsync<bool>("() => document.querySelector('.error-box') !== null");
        var bar = await Page.EvaluateAsync<bool>("() => { const e = document.getElementById('blazor-error-ui'); return !!e && getComputedStyle(e).display !== 'none'; }");
        _run.Check(!red && !bar, $"{where}: no red error box, no Blazor error bar");
    }

    private Task<int> BrokenImagesAsync() =>
        Page.EvaluateAsync<int>("() => [...document.querySelectorAll('.timeline-grid img')].filter(i => i.complete && i.naturalWidth === 0).length");

    // Waits (at most 60 s) until the number of loaded pictures has not changed for 4 s: nothing is on its way any more. Pictures far below
    // the screen are lazy and stay unloaded; they are not "on their way".
    private async Task WaitPicturesAtRestAsync()
    {
        const string Count = "() => [...document.querySelectorAll('.timeline-grid img')].filter(i => i.complete && i.naturalWidth > 0).length";
        var clock = Stopwatch.StartNew();
        var last = await Page.EvaluateAsync<int>(Count);
        var unchangedSince = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(60) && unchangedSince.Elapsed < TimeSpan.FromSeconds(4))
        {
            await Task.Delay(500, _token);
            var now = await Page.EvaluateAsync<int>(Count);
            if (now != last)
            {
                last = now;
                unchangedSince.Restart();
            }
        }
    }

    // The six thumbnails that step 2 asks for again (they carry data-again): how many of them failed.
    private Task<int> BrokenAskedAgainAsync() =>
        Page.EvaluateAsync<int>("() => [...document.querySelectorAll('.timeline-grid img[data-again]')].filter(i => i.complete && i.naturalWidth === 0).length");

    // For the report: how the pictures of the grid are doing (loaded / empty / still on their way).
    private Task<string> ImageStatsAsync() =>
        Page.EvaluateAsync<string>("() => { const imgs = [...document.querySelectorAll('.timeline-grid img')]; return `${imgs.length} pictures: ${imgs.filter(i => i.complete && i.naturalWidth > 0).length} loaded, ${imgs.filter(i => i.complete && i.naturalWidth === 0).length} empty, ${imgs.filter(i => !i.complete).length} still loading`; }");

    private Task<int> CellCountAsync() => Page.EvaluateAsync<int>("() => document.querySelectorAll('.timeline-grid [data-testid=cell]').length");

    private Task<int> MonthCountAsync() => Page.EvaluateAsync<int>("() => document.querySelectorAll('[data-testid=month]').length");

    // The text of the FIRST element with this test id (a page can have several, for example one calm text per month), or null.
    private async Task<string?> TryTextAsync(string testId) =>
        (await Page.EvaluateAsync<string?>($"() => {{ const e = document.querySelector('[data-testid={testId}]'); return e ? e.innerText : null; }}"))?.Trim();

    private async Task<string?> WaitTextAsync(string testId, int seconds)
    {
        await _d.WaitAsync(testId, seconds);
        return await TryTextAsync(testId);
    }

    // =====================================================================================================================
    // clean-up
    // =====================================================================================================================

    private async Task CleanUpAsync(string? oldStayAwake, string? oldDnd)
    {
        // Whatever happened: leave the phone clean, and this computer without temp servers, links or folders.
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var cleanup = limit.Token;
        var run = _run;

        if (_silent is not null)
        {
            await TryAsync(async () => await _silent.DisposeAsync());
            _silent = null;
        }

        await TryAsync(async () =>
        {
            await _d.StopAndClearAsync();
            run.Check(true, "The phone is clean again: the app's saved server address and login are deleted");
        });
        await TryAsync(async () =>
        {
            await _d.StartAppAsync();
            run.Check(await _d.WaitAsync("connect-title"), "The app starts on the Connect screen: no server, not logged in");
            await _d.CloseViewAsync();
        });

        foreach (var port in _d.Links.ToList())
        {
            await TryAsync(() => _d.UnlinkAsync(port));
        }

        var remaining = "";
        await TryAsync(async () => remaining = await _adb.RunAsync(["reverse", "--list"], cleanup));
        var ports = new[] { _phonePort, _server?.Address.Port ?? 0 }.Where(port => port != 0);
        run.Check(!ports.Any(port => remaining.Contains($"tcp:{port}", StringComparison.Ordinal)), "No link between the phone and this computer is left (adb reverse --list)");

        if (_server is not null)
        {
            await TryAsync(async () =>
            {
                await _server.DisposeAsync();
                run.Check(_server.ProcessGone && _server.PortFree && _server.FolderDeleted, "The server is stopped, its port is free and its folder is deleted");
            });
        }

        _copy?.Delete();

        if (oldDnd is not null)
        {
            await TryAsync(async () =>
            {
                await _app.RestoreDoNotDisturbAsync(oldDnd, cleanup);
                run.Check(true, "The phone's Do Not Disturb mode is back as it was");
            });
        }

        if (oldStayAwake is not null)
        {
            await TryAsync(async () =>
            {
                await _app.RestoreStayAwakeAsync(oldStayAwake, cleanup);
                run.Check(true, "The phone's \"stay awake while plugged in\" setting is back as it was");
            });
        }
    }

    // Cleaning up must go on even when one part cannot be done (for example the phone was unplugged).
    private async Task TryAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex) when (ex is VisualCheckException or PlaywrightException or IOException or HttpRequestException or OperationCanceledException or InvalidOperationException or TimeoutException)
        {
            _run.Note($"clean-up step failed: {ex.Message.Split('\n')[0]}");
        }
    }
}
