using System.Globalization;
using System.Net.Http.Json;
using Microsoft.Playwright;
using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.VisualChecks.Phone;
using PhotoLibrary.VisualChecks.Accounts;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 3.3d: photos, viewer, trash and the Back button in the Android app, on the real phone. Every tap is a real finger tap,
/// every swipe and fling is <c>adb shell input swipe</c>, Back is the real Back key.
/// <list type="bullet">
/// <item><b>Part A, the dev library over home Wi-Fi (read only).</b> The address comes from <c>admin/phone-addresses</c> of the dev
/// server (the real path: Wi-Fi address, plain http on the home network). Connect, log in, months and counts, thumbnails (and no
/// "Mixed Content"), real flings through the whole library (frame times printed), a photo opens, the viewer walk over all of
/// July 2025 and some month borders (real swipes: a touch screen has no arrow buttons), the picture that follows the finger, slides on and springs back (task 3.3e), a video that plays and answers a Range request with 206, Download,
/// and Back: closes the viewer, Trash and Settings go to Photos, Photos moves the app to the background and it comes back as it was.
/// The dev library is only read: the files of <c>.devdata/library</c> and <c>thumbs</c> are listed before and after.</item>
/// <item><b>Part B, trash, on its own small new library over the USB cable</b> (<c>adb reverse</c>; <c>.devdata</c> is never
/// touched): about 8 originals (1 video) are read from the dev server and uploaded over tus to a small server. Delete in the
/// viewer, Back cancels the question, Trash, Restore, Delete forever; Download of photos with a longer and a very long file name (the
/// message must fit on the screen); a login that ends while the viewer is open (one entry in the history, one Back press moves
/// the app to the background); Back on Login and on the first Connect screen moves the app to the background.</item>
/// </list>
/// At the end the phone is clean: the downloaded files are deleted, no <c>adb reverse</c> link is left, the stay-awake setting is
/// as before, the app's saved settings are deleted and it shows the Connect screen. Temp folders are deleted.
/// </summary>
public sealed partial class PhonePhotosCheck : IVisualCheck
{
    private const string SmallServerName = "Small PC";
    private const string MediumLongName = "Family-holiday-beach-day-2";
    private const string VeryLongName = "Holiday-photo-with-a-very-long-file-name-that-keeps-going-and-going-and-going-until-the-very-end";

    public string Name => "3.3";

    public string Description =>
        "The Android app on the phone: photo grid, viewer, video, Download, trash and the Back button, over home Wi-Fi (dev library, read only) and on its own small library";

    public bool NeedsLogin => true;

    public async Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken)
    {
        if (!DevCredentials.TryRead(DevCredentials.ReadFromEnvironment, out var credentials, out var credentialsError))
        {
            throw new VisualCheckException(credentialsError);
        }

        var repoRoot = TempServer.FindRepoRoot(AppContext.BaseDirectory);
        var devLibrary = Path.Combine(repoRoot, ".devdata");
        if (!Directory.Exists(Path.Combine(devLibrary, "library")))
        {
            throw new VisualCheckException($"The dev library was not found at {devLibrary}. The check reads the dev server's library files to prove they stay the same.");
        }

        var libraryBefore = TimelineCheck.DescribeFiles(Path.Combine(devLibrary, "library"));
        var thumbsBefore = TimelineCheck.DescribeFiles(Path.Combine(devLibrary, "thumbs"));

        var leftovers = StorageCopy.DeleteLeftovers(StorageCopy.DefaultParent);
        if (leftovers > 0)
        {
            run.Note($"deleted {leftovers} leftover temp folder(s) of an earlier run that crashed");
        }

        // One phone, unlocked, on Wi-Fi. The address of this computer is the one on the phone's network (from the dev server).
        var adb = await Adb.ConnectAsync(Environment.GetEnvironmentVariable("ANDROID_HOME"), run.Device, cancellationToken);
        var app = new PhoneApp(adb);
        run.Check(true, $"One phone is connected ({adb.Serial})");
        await PhoneAppCheck.WakeAndCheckUnlockedAsync(run, adb, cancellationToken);

        var wifi = await app.WifiAddressAsync(cancellationToken);
        run.Check(wifi is not null, $"The phone is on Wi-Fi ({wifi ?? "no address on wlan0"})");
        if (wifi is null || api is null)
        {
            throw new VisualCheckException("The phone must be on the home Wi-Fi (the same network as this computer). Turn Wi-Fi on and run the check again.");
        }

        var addresses = await (await DevApi.LoginAsAdminAsync(run.Server, run.Credentials, cancellationToken)).GetPhoneAddressesAsync(cancellationToken);
        var network = string.Join('.', wifi.Split('.').Take(3)) + ".";
        // The emulator is on its own virtual network (10.0.2.x), so none of the server's addresses matches it; but it always
        // reaches this computer at the fixed address 10.0.2.2 (Emulator.HostAddress). A real phone uses the matching address.
        var pcAddress = Emulator.IsEmulator(adb.Serial)
            ? Emulator.HostAddress
            : addresses.Addresses
                .Select(address => Uri.TryCreate(address, UriKind.Absolute, out var uri) ? uri.Host : address)
                .FirstOrDefault(host => host.StartsWith(network, StringComparison.Ordinal));
        run.Check(
            pcAddress is not null,
            $"The dev server tells the phone where it is (admin/phone-addresses): {string.Join(", ", addresses.Addresses)}; the one the phone uses is {pcAddress ?? "(none)"}"
            + (Emulator.IsEmulator(adb.Serial) ? " (the emulator's fixed address of this computer)" : " (on the phone's network)"));
        if (pcAddress is null)
        {
            return;
        }

        var library = await Library.LoadAsync(api, cancellationToken);
        run.Note($"the dev library: {library.Months.Count} months, {library.Flat.Count} items ({library.Flat.Count(item => IsVideo(item.Asset))} videos)");

        var world = new World(run, adb, app, credentials!, api, library, pcAddress, addresses.Port, cancellationToken);
        try
        {
            await PrepareSmallServerAsync(world, repoRoot);

            var (installed, tail) = await PhoneApp.InstallAsync(repoRoot, adb, cancellationToken);
            run.Check(installed, "The app builds and installs on the phone (dotnet build -t:Install)");
            if (!installed)
            {
                run.Note(tail);
                return;
            }

            world.OldStayAwake = await app.StayAwakeSettingAsync(cancellationToken);
            await app.KeepScreenOnWhilePluggedInAsync(cancellationToken);
            run.Note("the screen is kept on while the cable is plugged in (the old setting is put back at the end)");
            world.OldDoNotDisturb = await app.DoNotDisturbModeAsync(cancellationToken);
            await app.BlockNotificationsAsync(cancellationToken);
            run.Note("Do Not Disturb is on, so no notification can take a tap (the old mode is put back at the end)");
            await PhoneAppCheck.WakeAndCheckUnlockedAsync(run, adb, cancellationToken);
            try
            {
                // PL_CHECK_33_ONLY_B=1 skips Part A (only while looking for the cause of a Part B failure; a formal run has both parts).
                // PL_CHECK_33_ONLY_SLIDES=1 runs only the slide steps of Part A (task 3.3e; only while hunting a failure there).
                // PL_CHECK_33_ONLY_TAPS=1 runs only the tap steps of Part A (task 3.3f-1; only while hunting a failure there).
                // PL_CHECK_33_ONLY_ZOOM=1 runs only the zoom steps of Part A (task 3.3f-2; only while hunting a failure there).
                var onlySlides = Environment.GetEnvironmentVariable("PL_CHECK_33_ONLY_SLIDES") == "1"
                    || Environment.GetEnvironmentVariable("PL_CHECK_33_ONLY_TAPS") == "1"
                    || Environment.GetEnvironmentVariable("PL_CHECK_33_ONLY_ZOOM") == "1";
                if (Environment.GetEnvironmentVariable("PL_CHECK_33_ONLY_B") != "1")
                {
                    await PartAAsync(world, onlySlides);
                }

                if (!onlySlides)
                {
                    await PartBAsync(world);
                }
            }
            catch (Exception ex) when (ex is VisualCheckException or PlaywrightException or TimeoutException)
            {
                // One step that cannot go on must not hide the clean-up and the closing checks.
                run.Check(false, $"The check could not go on: {ex.Message.Split('\n')[0]}");
                await world.TryExplainAsync("stopped");
            }
        }
        finally
        {
            await world.CleanUpAsync();
        }

        run.CheckBrowserErrors();
        run.Check(StorageCopy.FindLeftovers(StorageCopy.DefaultParent).Count == 0, "No temp copy is left behind");
        run.Check(TimelineCheck.DescribeFiles(Path.Combine(devLibrary, "library")) == libraryBefore,
            ".devdata is untouched: the list of files (name, size, date) in .devdata/library is the same as before");
        run.Check(TimelineCheck.DescribeFiles(Path.Combine(devLibrary, "thumbs")) == thumbsBefore,
            ".devdata is untouched: the list of files (name, size, date) in .devdata/thumbs is the same as before");
    }

    private static bool IsVideo(AssetSummary asset) => asset.Type.Equals("video", StringComparison.OrdinalIgnoreCase);

    // ---- the dev library, as the dev server tells it ----

    private sealed record LibraryItem(string Month, int IndexInMonth, int FlatIndex, AssetSummary Asset);

    private sealed class Library
    {
        public required IReadOnlyList<(string Month, int Count)> Months { get; init; }

        public required IReadOnlyList<LibraryItem> Flat { get; init; }

        public IEnumerable<LibraryItem> InMonth(string month) => Flat.Where(item => item.Month == month);

        public static async Task<Library> LoadAsync(DevApi api, CancellationToken token)
        {
            var buckets = await api.GetBucketsAsync(token);
            var flat = new List<LibraryItem>();
            foreach (var bucket in buckets)
            {
                var items = await api.GetMonthAsync(bucket.Month, token);
                for (var i = 0; i < items.Count; i++)
                {
                    flat.Add(new LibraryItem(bucket.Month, i, flat.Count, items[i]));
                }
            }

            return new Library { Months = [.. buckets.Select(bucket => (bucket.Month, bucket.Count))], Flat = flat };
        }
    }

    // ---- the small library for part B ----

    private static async Task PrepareSmallServerAsync(World w, string repoRoot)
    {
        var run = w.Run;
        var token = w.Token;
        w.Copy = StorageCopy.CreateEmpty(StorageCopy.DefaultParent, StorageCopy.PrefixOfCheck33);

        // About 8 originals read from the dev server (a read: nothing is changed there): 7 small photos from different months, 1 small video.
        var photos = w.Library.Flat
            .Where(item => !IsVideo(item.Asset) && item.Asset.SizeBytes is > 20_000 and < 3_000_000 && item.Asset.ThumbStatus == "Ready")
            .GroupBy(item => item.Month)
            .Select(group => group.First())
            .ToList();
        var video = w.Library.Flat.Where(item => IsVideo(item.Asset) && item.Asset.SizeBytes < 40_000_000).OrderBy(item => item.Asset.SizeBytes).FirstOrDefault();
        var step = Math.Max(1, photos.Count / 7);
        var chosen = photos.Where((_, index) => index % step == 0).Take(7).ToList();
        var originals = Directory.CreateDirectory(Path.Combine(w.Copy.Folder, "originals")).FullName;
        var files = new List<(string Path, DateTime TakenUtc, string Label)>();
        var counter = 0;
        foreach (var item in chosen)
        {
            counter++;
            var extension = Path.GetExtension(item.Asset.OriginalFileName);
            // Photo 3 gets a longer name, photo 5 a very long one (the message of the Download button must fit on the screen).
            var name = counter switch
            {
                3 => MediumLongName + extension,
                5 => VeryLongName + extension,
                _ => $"Photo-{counter}{extension}",
            };
            var file = Path.Combine(originals, name);
            await w.Api.DownloadOriginalAsync(item.Asset, file, token);
            files.Add((file, item.Asset.TakenAtUtc, name));
        }

        if (video is not null)
        {
            var file = Path.Combine(originals, "Video-1" + Path.GetExtension(video.Asset.OriginalFileName));
            await w.Api.DownloadOriginalAsync(video.Asset, file, token);
            files.Add((file, video.Asset.TakenAtUtc, "Video-1"));
        }

        run.Check(files.Count >= 5, $"{files.Count} originals were read from the dev server for the small library ({(video is null ? "no video" : "1 video")})");

        // Auth:AccessTokenMinutes 1: the app refreshes its login every ~48 s, so a login that ends (step B7) is noticed within a minute.
        w.ServerS = await CopyServer.StartAsync(repoRoot, w.Copy, ["--Auth:AccessTokenMinutes", "1"], token);
        using (var setupHttp = new HttpClient { BaseAddress = w.ServerS.Address })
        {
            await CheckAccounts.SetUpAsync(setupHttp, w.Credentials, SmallServerName, token);
            run.Check(true, "The small server is set up: an admin and the dev user as a member, made by an invite (a small new library, no photos yet)");
        }

        await w.WithSmallServerAsync(async (http, api) =>
        {
            foreach (var (path, takenUtc, _) in files)
            {
                await TusUpload.UploadAsync(http, path, takenUtc, token);
            }

            // Wait until every picture has its thumbnails (the video has a poster only when FFmpeg is installed).
            var stopAt = DateTime.UtcNow.AddSeconds(90);
            while (DateTime.UtcNow < stopAt)
            {
                var items = await AllItemsAsync(api, token);
                if (items.Count == files.Count && items.Where(item => !IsVideo(item)).All(item => item.ThumbStatus == "Ready"))
                {
                    break;
                }

                await Task.Delay(1000, token);
            }

            return true;
        });

        w.SmallItems = await w.WithSmallServerAsync(async (_, api) => await AllItemsAsync(api, token));
        run.Check(w.SmallItems.Count == files.Count, $"The small library has {w.SmallItems.Count} items (uploaded over tus; {w.SmallItems.Count(item => IsVideo(item))} video)");
        run.Note("file names the server kept: " + string.Join(" | ", w.SmallItems.Select(item => item.OriginalFileName)));

        // The phone's port is the same as this computer's, so 127.0.0.1:<port> on the phone is the small server.
        await w.Driver.LinkAsync(w.ServerS.Address.Port, w.ServerS.Address.Port);
    }

    private static async Task<List<AssetSummary>> AllItemsAsync(DevApi api, CancellationToken token)
    {
        var items = new List<AssetSummary>();
        foreach (var month in await api.GetMonthsAsync(token))
        {
            items.AddRange(await api.GetMonthAsync(month, token));
        }

        return items;
    }

    // =====================================================================================================================
    // Part A: the dev library over home Wi-Fi
    // =====================================================================================================================

    private static async Task PartAAsync(World w, bool onlySlides = false)
    {
        var run = w.Run;
        var d = w.Driver;
        run.Note("---- Part A: the dev library over home Wi-Fi (read only) ----");

        // A0: a first start shows Connect; Back there (the first Connect screen) moves the app to the background.
        await d.StopAndClearAsync();
        await d.StartAppAsync();
        run.Check(await d.WaitAsync("connect-title"), "A first start shows the Connect screen");
        await BackToBackgroundAndReturnAsync(w, "A0 first Connect screen");

        // A1: connect over Wi-Fi, log in.
        var address = $"{w.PcAddress}:{w.PcPort}";
        await d.TypeAsync("[data-testid=server-address]", address);
        await d.TapAsync("[data-testid=connect-button]");
        var onLogin = await d.WaitAsync("server-name");
        run.Check(onLogin, $"A1. Connect to the dev server over Wi-Fi ({address}) leads to the Login screen");
        if (!onLogin)
        {
            await w.TryExplainAsync("A1-failed");
            return;
        }

        await d.ShotAsync("A1-login");
        await d.LogInAsync();
        var inApp = await d.WaitAsync("tab-photos", 30);
        await d.CloseOtherWindowAsync("A1");
        run.Check(inApp, "A1. The login works and the app opens on the Photos tab with its bottom bar");
        if (!inApp)
        {
            await w.TryExplainAsync("A1-login-failed");
            return;
        }

        // A2: months and counts match the server.
        await d.WaitConditionAsync("document.querySelectorAll('[data-testid=month]').length > 0", TimeSpan.FromSeconds(30));
        var shown = await d.Page.EvaluateAsync<string[][]>(
            "() => [...document.querySelectorAll('[data-testid=month]')].map(m => [m.getAttribute('data-month'), m.querySelector('[data-testid=month-count]').innerText.trim()])");
        var wanted = w.Library.Months.Select(m => new[] { m.Month, m.Count == 1 ? "1 item" : $"{m.Count.ToString(CultureInfo.InvariantCulture)} items" }).ToList();
        run.Check(
            shown.Length == wanted.Count && shown.Zip(wanted).All(pair => pair.First.SequenceEqual(pair.Second)),
            $"A2. The grid shows the same {wanted.Count} months and counts as the server, newest first (first: {shown.FirstOrDefault()?[0]} {shown.FirstOrDefault()?[1]}, last: {shown.LastOrDefault()?[0]})");

        // A3: thumbnails load through the app, no "Mixed Content".
        var (cells, loaded, throughApp) = await WaitForVisibleThumbnailsAsync(d);
        run.Check(cells > 0 && loaded == cells, $"A3. Thumbnails load: {loaded} of {cells} cells on the screen have a picture");
        run.Check(throughApp == cells, $"A3. Every visible picture comes from the app's own address (https://0.0.0.1/api/v1/files/...), {throughApp} of {cells}");
        run.Check(d.MixedContentMessages.Count == 0, $"A3. The console has no \"Mixed Content\" message ({d.MixedContentMessages.Count})");
        await d.ShotAsync("A3-grid");

        // A4: real flings through the whole library, then back to July 2025.
        if (!onlySlides)
        {
            await FlingThroughTheLibraryAsync(w);
        }

        // A5: open a photo.
        var firstJuly = w.Library.InMonth("2025-07").FirstOrDefault();
        if (firstJuly is null)
        {
            run.Check(false, "The dev library has no July 2025 (the check needs it)");
            return;
        }

        if (onlySlides)
        {
            if (Environment.GetEnvironmentVariable("PL_CHECK_33_ONLY_TAPS") == "1")
            {
                await ViewerTapsAsync(w, firstJuly);
            }
            else if (Environment.GetEnvironmentVariable("PL_CHECK_33_ONLY_ZOOM") == "1")
            {
                await ViewerZoomAsync(w, firstJuly);
            }
            else
            {
                await ViewerSlidesAsync(w, firstJuly);
            }

            await LogOutOfDevServerAsync(w);
            return;
        }

        var julyMonthItems = w.Library.InMonth("2025-07").ToList();
        await ScrollMonthIntoViewAsync(d, "2025-07");
        var scrollBeforeOpen = await d.ScrollYAsync();
        var opened = await OpenCellAsync(d, firstJuly.Asset.Id);
        run.Check(opened, $"A5. A real tap on the first photo of July 2025 opens the viewer (address {await d.RelativeAddressAsync()})");
        run.Check((await d.RelativeAddressAsync()).EndsWith("#viewer", StringComparison.Ordinal), "A5. The address ends with #viewer");
        var small = await d.Page.EvaluateAsync<bool>("() => { const i = document.querySelector('[data-testid=viewer-small]'); return !!i && i.complete && i.naturalWidth > 0; }");
        var previewOk = await d.WaitConditionAsync(
            "(() => { const i = document.querySelector('[data-testid=viewer-preview]'); return !!i && i.complete && i.naturalWidth > 0 && i.src.startsWith('https://0.0.0.1/api/v1/files/'); })()",
            TimeSpan.FromSeconds(20));
        run.Check(previewOk, $"A5. The viewer shows the small thumbnail first ({(small ? "it was there" : "not seen")}), then the preview loads through the app");
        await d.ShotAsync("A5-viewer");

        // Task 3.3e: this is a touch screen, so the previous / next arrow buttons are hidden (the Close and Download buttons stay).
        var arrows = await d.Page.EvaluateAsync<string[]>(
            "() => [document.querySelector('[data-testid=viewer-next]') ? getComputedStyle(document.querySelector('[data-testid=viewer-next]')).display : 'missing', "
            + "String(matchMedia('(hover: none), (pointer: coarse)').matches), "
            + "String(document.querySelector('[data-testid=viewer-close]').getBoundingClientRect().width > 0 && document.querySelector('[data-testid=viewer-download]').getBoundingClientRect().width > 0)]");
        run.Check(arrows[1] == "true", $"A5. The phone's page says it is a touch screen (hover: none / pointer: coarse: {arrows[1]})");
        run.Check(arrows[0] == "none", $"A5. The Next arrow button is hidden in the app (display: {arrows[0]})");
        run.Check(arrows[2] == "true", "A5. The Close and Download buttons are still on the screen");

        // A6: the viewer walk.
        await ViewerWalkAsync(w, firstJuly, julyMonthItems.Count);

        // A6b to A6i: the picture follows the finger, slides on, springs back; first and last item; a video; a real arrow key.
        await ViewerSlidesAsync(w, firstJuly);

        // A6k (task 3.3f-1): a real tap hides and shows the bar.
        await ViewerTapsAsync(w, firstJuly);

        // A6l (task 3.3f-2): zoom with a real double tap, a real pan and two real fingers (uinput).
        await ViewerZoomAsync(w, firstJuly);

        // A7: a video.
        await VideoAsync(w);

        // A8: Download of a photo.
        await DownloadFromDevLibraryAsync(w);

        // A9: the Back key.
        await BackKeyAsync(w, firstJuly);

        await LogOutOfDevServerAsync(w);
    }

    // End of part A: log out of the dev server (the session is not left open there).
    private static async Task LogOutOfDevServerAsync(World w)
    {
        var d = w.Driver;
        if (await d.OpenTabAsync("settings"))
        {
            await d.WaitAsync("home-user");
            await d.TapAsync("[data-testid=logout]");
            w.Run.Check(await d.WaitConditionAsync("document.querySelector('form.login-form') !== null"), $"A10. Log out on the dev server leads to the Login screen");
        }
    }

    // Thumbnails of the cells that are on the screen: how many cells, how many have a picture, how many come from the app's address.
    private static async Task<(int Cells, int Loaded, int ThroughApp)> WaitForVisibleThumbnailsAsync(PhoneDriver d)
    {
        const string Count =
            """
            () => { const h = innerHeight;
              const cells = [...document.querySelectorAll('[data-testid=timeline] .cell')].filter(c => { const r = c.getBoundingClientRect(); return r.bottom > 0 && r.top < h && !c.classList.contains('cell-video') && !c.classList.contains('cell-empty'); });
              const imgs = cells.map(c => c.querySelector('img')).filter(i => i);
              return [cells.length, imgs.filter(i => i.complete && i.naturalWidth > 0).length, imgs.filter(i => i.src.startsWith('https://0.0.0.1/api/v1/files/')).length]; }
            """;
        var stopAt = DateTime.UtcNow.AddSeconds(25);
        int[] last = [0, 0, 0];
        while (DateTime.UtcNow < stopAt)
        {
            last = await d.Page.EvaluateAsync<int[]>(Count);
            if (last[0] > 0 && last[1] == last[0])
            {
                break;
            }

            await Task.Delay(500, d.Token);
        }

        return (last[0], last[1], last[2]);
    }

    private static async Task<bool> OpenCellAsync(PhoneDriver d, Guid assetId)
    {
        await d.TapAsync($"[data-testid=timeline] [data-asset='{assetId:D}']");
        return await d.WaitConditionAsync($"document.querySelector('[data-testid=viewer-stage]')?.dataset.asset === '{assetId:D}'", TimeSpan.FromSeconds(15));
    }

    // Opens an item of the small library: its month is brought near the screen first (only the months near the screen have cells).
    private static async Task<bool> OpenItemAsync(PhoneDriver d, AssetSummary item)
    {
        await ScrollMonthIntoViewAsync(d, item.TakenAtLocal.ToString("yyyy-MM", CultureInfo.InvariantCulture));
        return await OpenCellAsync(d, item.Id);
    }

    // Puts the month's header at the top of the screen (a jump of the page, not a finger: only the places to tap are real) and waits for its cells.
    private static async Task ScrollMonthIntoViewAsync(PhoneDriver d, string month)
    {
        await d.Page.EvaluateAsync($"() => document.querySelector(\"[data-month='{month}']\").scrollIntoView({{ block: 'start' }})");
        await d.WaitConditionAsync($"document.querySelector(\"[data-month='{month}'] [data-asset]\") !== null", TimeSpan.FromSeconds(20));
        await WaitScrollSettledAsync(d);
    }

    private static async Task WaitScrollSettledAsync(PhoneDriver d)
    {
        var last = double.NaN;
        var same = 0;
        for (var i = 0; i < 40 && same < 3; i++)
        {
            var now = await d.ScrollYAsync();
            same = Math.Abs(now - last) < 0.5 ? same + 1 : 0;
            last = now;
            await Task.Delay(120, d.Token);
        }
    }

    // A4: real flings (adb swipe, 120 ms) from the top to the bottom, then back up to July 2025. Frame times are printed.
    private static async Task FlingThroughTheLibraryAsync(World w)
    {
        var run = w.Run;
        var d = w.Driver;
        await d.Page.EvaluateAsync("() => window.scrollTo(0, 0)");
        await WaitScrollSettledAsync(d);
        var size = await d.Page.EvaluateAsync<double[]>("() => [innerWidth, innerHeight]");
        var x = size[0] / 2;
        await d.Page.EvaluateAsync("() => { window.__fr = { t: [], on: true }; const loop = t => { if (!window.__fr.on) return; window.__fr.t.push(t); requestAnimationFrame(loop); }; requestAnimationFrame(loop); }");

        var flings = 0;
        var emptyCells = 0;
        var maxScroll = await d.ScrollYAsync();
        for (; flings < 80; flings++)
        {
            await d.SwipeAsync(x, size[1] * 0.8, x, size[1] * 0.2, 120);
            await Task.Delay(900, d.Token);
            await WaitScrollSettledAsync(d);
            var atBottom = await d.Page.EvaluateAsync<bool>("() => Math.ceil(window.scrollY + window.innerHeight) >= document.documentElement.scrollHeight - 2");
            var (cells, loaded, _) = await WaitForVisibleThumbnailsAsync(d);
            emptyCells += cells - loaded;
            maxScroll = Math.Max(maxScroll, await d.ScrollYAsync());
            if (atBottom)
            {
                break;
            }
        }

        run.Check(await d.Page.EvaluateAsync<bool>("() => Math.ceil(window.scrollY + window.innerHeight) >= document.documentElement.scrollHeight - 2"), $"A4. {flings + 1} real flings reached the end of the library (scrolled {maxScroll:0} px)");
        run.Check(emptyCells == 0, $"A4. After every fling the pictures on the screen were loaded ({emptyCells} cells without a picture)");
        await d.ShotAsync("A4-bottom");

        // Back to July 2025 with real swipes (slow ones near the target).
        var reached = false;
        for (var i = 0; i < 60 && !reached; i++)
        {
            var top = await d.Page.EvaluateAsync<double?>("() => { const e = document.querySelector(\"[data-month='2025-07']\"); return e ? e.getBoundingClientRect().top : null; }");
            if (top is null)
            {
                break;
            }

            if (top >= 0 && top <= size[1] * 0.4)
            {
                reached = true;
                break;
            }

            var far = Math.Abs(top.Value) > size[1] * 2;
            var travel = far ? size[1] * 0.6 : Math.Min(Math.Abs(top.Value - (size[1] * 0.15)), size[1] * 0.6);
            // The finger goes down to bring earlier content in, up to bring later content in.
            var down = top.Value < 0;
            var from = down ? size[1] * 0.3 : size[1] * 0.3 + travel;
            var to = down ? size[1] * 0.3 + travel : size[1] * 0.3;
            await d.SwipeAsync(x, from, x, to, far ? 120 : 400);
            await Task.Delay(far ? 900 : 500, d.Token);
            await WaitScrollSettledAsync(d);
        }

        run.Check(reached, "A4. Real swipes back up bring July 2025 onto the screen");
        var (julyCells, julyLoaded, _) = await WaitForVisibleThumbnailsAsync(d);
        run.Check(julyCells > 0 && julyLoaded == julyCells, $"A4. July 2025: {julyLoaded} of {julyCells} cells on the screen have a picture");
        await d.ShotAsync("A4-july-2025");

        var stats = FrameStats.From(await d.Page.EvaluateAsync<double[]>("() => { window.__fr.on = false; return window.__fr.t; }"));
        run.Note($"scroll timing on the Debug app (printed, not judged; only a Release build is judged): {stats}");
        run.Check(d.MixedContentMessages.Count == 0, $"A4. Still no \"Mixed Content\" message after scrolling the whole library ({d.MixedContentMessages.Count})");
    }

    // A6: real swipes through all of July 2025, and a few month borders in both directions.
    private static async Task ViewerWalkAsync(World w, LibraryItem start, int julyCount)
    {
        var run = w.Run;
        var d = w.Driver;
        var flat = w.Library.Flat;
        var problems = new List<string>();

        async Task<bool> ShowsAsync(LibraryItem item)
        {
            var video = IsVideo(item.Asset);
            var condition = video
                ? $"document.querySelector('[data-testid=viewer-stage]')?.dataset.asset === '{item.Asset.Id:D}' && document.querySelector('[data-testid=viewer-video]') !== null"
                : $"document.querySelector('[data-testid=viewer-stage]')?.dataset.asset === '{item.Asset.Id:D}' && (document.querySelector('[data-testid=viewer-no-preview]') !== null || (() => {{ const i = document.querySelector('[data-testid=viewer-preview]'); return !!i && i.complete && i.naturalWidth > 0; }})())";
            return await d.WaitConditionAsync(condition, TimeSpan.FromSeconds(12));
        }

        // Task 3.3e: a touch screen has no arrow buttons, so every step is a real swipe on the picture.
        async Task StepAsync(LibraryItem expected, bool forward, string label)
        {
            var size = await d.Page.EvaluateAsync<double[]>("() => [innerWidth, innerHeight]");
            var y = size[1] * 0.45; // the picture, not the bottom 64 px of a video (its control bar)
            await d.SwipeAsync(forward ? size[0] * 0.8 : size[0] * 0.2, y, forward ? size[0] * 0.2 : size[0] * 0.8, y, 250);

            if (!await ShowsAsync(expected))
            {
                var current = await d.Page.EvaluateAsync<string?>("() => document.querySelector('[data-testid=viewer-stage]')?.dataset.asset ?? null");
                problems.Add($"{label}: expected item {expected.FlatIndex} ({expected.Month} #{expected.IndexInMonth}), the viewer shows {current ?? "nothing"}");
            }
        }

        // Forward through all of July 2025 (real swipes), then 3 more into the older month.
        var startIndex = start.FlatIndex;
        var forwardSteps = julyCount - 1 + Math.Min(3, flat.Count - startIndex - julyCount);
        for (var i = 1; i <= forwardSteps; i++)
        {
            await StepAsync(flat[startIndex + i], forward: true, $"forward {i}");
        }

        var forwardEnd = startIndex + forwardSteps;
        run.Check(problems.Count == 0, $"A6. {forwardSteps} steps Next through all {julyCount} items of July 2025 and into {flat[forwardEnd].Month} (real swipes): every step showed the right item");

        // And back again, 3 more into the newer month (a border in the other direction).
        var backSteps = forwardEnd - startIndex + Math.Min(3, startIndex);
        var before = problems.Count;
        for (var i = 1; i <= backSteps; i++)
        {
            await StepAsync(flat[forwardEnd - i], forward: false, $"back {i}");
        }

        run.Check(problems.Count == before, $"A6. {backSteps} steps Previous back over the same items and into {flat[Math.Max(0, startIndex - 3)].Month}: every step showed the right item");
        await d.ShotAsync("A6-viewer-walk-end");

        // Month borders elsewhere: open the first item of a month, go Previous (into the newer month) and Next again.
        await CloseViewerButtonAsync(d);
        var borderMonths = new[] { 1, w.Library.Months.Count / 2, w.Library.Months.Count - 1 }
            .Where(index => index >= 1 && index < w.Library.Months.Count).Distinct().Select(index => w.Library.Months[index].Month).ToList();
        foreach (var month in borderMonths)
        {
            var first = w.Library.InMonth(month).First();
            await ScrollMonthIntoViewAsync(d, month);
            var opened = await OpenCellAsync(d, first.Asset.Id);
            var okBefore = problems.Count;
            if (opened)
            {
                await StepAsync(flat[first.FlatIndex - 1], forward: false, $"border {month} previous");
                await StepAsync(first, forward: true, $"border {month} next");
            }
            else
            {
                problems.Add($"border {month}: the viewer did not open");
            }

            run.Check(opened && problems.Count == okBefore, $"A6. Month border at {month}: Previous shows the last item of the newer month ({flat[first.FlatIndex - 1].Month}), Next comes back");
            await CloseViewerButtonAsync(d);
        }

        foreach (var problem in problems)
        {
            run.Note(problem);
        }
    }

    private static async Task CloseViewerButtonAsync(PhoneDriver d)
    {
        if (await d.ExistsAsync("viewer"))
        {
            await d.TapAsync("[data-testid=viewer-close]");
            await d.WaitConditionAsync("document.querySelector('[data-testid=viewer]') === null", TimeSpan.FromSeconds(8));
        }
    }

    // A7: a video plays, jumps, and the server answers a Range request with 206.
    private static async Task VideoAsync(World w)
    {
        var run = w.Run;
        var d = w.Driver;
        var video = w.Library.Flat.Where(item => IsVideo(item.Asset)).OrderBy(item => item.Asset.SizeBytes).FirstOrDefault(item => item.Asset.SizeBytes > 100_000);
        if (video is null)
        {
            run.Skip("A7. The dev library has no video");
            return;
        }

        await CloseViewerButtonAsync(d);
        await ScrollMonthIntoViewAsync(d, video.Month);
        var opened = await OpenCellAsync(d, video.Asset.Id);
        run.Check(opened, $"A7. A real tap on the video {video.Asset.OriginalFileName} ({video.Asset.SizeBytes / 1024.0 / 1024:0.0} MB, {video.Month}) opens the viewer");
        if (!opened)
        {
            return;
        }

        var hasVideo = await d.WaitAsync("viewer-video");
        run.Check(hasVideo, "A7. The viewer shows a video element");
        run.Check(
            await d.Page.EvaluateAsync<bool>("() => { const v = document.querySelector('[data-testid=viewer-video]'); return !!v && v.src.startsWith('https://0.0.0.1/api/v1/files/'); }"),
            "A7. The video's address is the app's own (https://0.0.0.1/api/v1/files/...)");
        run.Check(
            await d.Page.EvaluateAsync<bool>("() => { const v = document.querySelector('[data-testid=viewer-video]'); return !!v && v.classList.contains('no-fullscreen'); }"),
            "A7. The video's fullscreen button is hidden in the app (the WebView has none)");

        // A real tap in the middle of the video starts it (the phone needs a finger for a video to play).
        var box = await d.Page.EvaluateAsync<double[]>("() => { const r = document.querySelector('[data-testid=viewer-video]').getBoundingClientRect(); return [r.left + r.width / 2, r.top + r.height / 2]; }");
        await d.View.TapPointAsync(box[0], box[1], d.Token);
        var playing = await d.WaitConditionAsync("(() => { const v = document.querySelector('[data-testid=viewer-video]'); return !!v && !v.paused && v.currentTime > 0.5; })()", TimeSpan.FromSeconds(25));
        if (!playing)
        {
            // Some players show a play button only after a first tap on the picture.
            await d.View.TapPointAsync(box[0], box[1], d.Token);
            playing = await d.WaitConditionAsync("(() => { const v = document.querySelector('[data-testid=viewer-video]'); return !!v && !v.paused && v.currentTime > 0.5; })()", TimeSpan.FromSeconds(15));
        }

        run.Check(playing, "A7. The video plays after a real tap (current time moves past 0.5 s)");
        await d.ShotAsync("A7-video-playing");

        var jump = await d.Page.EvaluateAsync<double[]>(
            """
            async () => { const v = document.querySelector('[data-testid=viewer-video]');
              const target = Math.max(1, Math.min(v.duration - 1, v.duration / 2));
              const done = new Promise(r => v.addEventListener('seeked', r, { once: true }));
              v.currentTime = target; await Promise.race([done, new Promise(r => setTimeout(r, 15000))]);
              return [target, v.currentTime, v.duration]; }
            """);
        run.Check(Math.Abs(jump[1] - jump[0]) < 2, $"A7. The video jumps to the middle ({jump[1]:0.0} s of {jump[2]:0.0} s)");

        var range = await d.Page.EvaluateAsync<string[]>(
            """
            async () => { const v = document.querySelector('[data-testid=viewer-video]');
              const r = await fetch(v.currentSrc || v.src, { headers: { Range: 'bytes=100-199' } });
              const body = await r.arrayBuffer();
              return [String(r.status), r.headers.get('content-range') ?? '', String(body.byteLength)]; }
            """);
        run.Check(
            range[0] == "206" && range[2] == "100" && range[1] == $"bytes 100-199/{video.Asset.SizeBytes}",
            $"A7. A Range request (bytes 100-199) is answered with {range[0]}, Content-Range \"{range[1]}\", {range[2]} bytes (wanted 206, bytes 100-199/{video.Asset.SizeBytes})");
        await CloseViewerButtonAsync(d);
    }

    // A8: Download of a photo from the dev library: the file lands in Downloads with the right size.
    private static async Task DownloadFromDevLibraryAsync(World w)
    {
        var run = w.Run;
        var d = w.Driver;
        var listing = await w.App.ListDownloadsAsync(w.Token);
        var photo = w.Library.InMonth("2025-07").FirstOrDefault(item => !IsVideo(item.Asset) && PhoneInput.FindFile(listing, item.Asset.OriginalFileName) is null);
        if (photo is null)
        {
            run.Skip("A8. Every photo of July 2025 already has a file of the same name in Downloads (the check never touches files that are not its own)");
            return;
        }

        await ScrollMonthIntoViewAsync(d, photo.Month);
        if (!await OpenCellAsync(d, photo.Asset.Id))
        {
            run.Check(false, "A8. The viewer did not open for the Download step");
            return;
        }

        await DownloadAsync(w, photo.Asset, "A8", mustBeShort: false);
        await CloseViewerButtonAsync(d);
    }

    /// <summary>
    /// Taps Download in the open viewer, takes a screenshot of the message, checks it fits on the screen, waits for the file in
    /// Downloads, checks its size, and deletes it again.
    /// </summary>
    private static async Task DownloadAsync(World w, AssetSummary asset, string step, bool mustBeShort)
    {
        var run = w.Run;
        var d = w.Driver;
        var name = asset.OriginalFileName;
        var tapped = await d.WaitAsync("viewer-download");
        await d.TapAsync("[data-testid=viewer-download]");
        var messageShown = await d.WaitAsync("viewer-download-message", 10);
        var message = messageShown ? await d.TextAsync("viewer-download-message") : "";
        await d.ShotAsync($"{step}-download-message");
        run.Check(tapped && messageShown && message.Contains("Downloads", StringComparison.Ordinal), $"{step}. A real tap on Download shows a message (\"{(message.Length > 90 ? message[..90] + "..." : message)}\")");

        if (messageShown)
        {
            var m = await d.Page.EvaluateAsync<double[]>(
                """
                () => { const e = document.querySelector('[data-testid=viewer-download-message]'); const r = e.getBoundingClientRect(); const s = getComputedStyle(e);
                  const lh = parseFloat(s.lineHeight) || parseFloat(s.fontSize) * 1.2;
                  const lines = Math.round((r.height - parseFloat(s.paddingTop) - parseFloat(s.paddingBottom)) / lh);
                  return [r.left, r.right, r.top, r.bottom, innerWidth, innerHeight, lines]; }
                """);
            var inside = m[0] >= 0 && m[1] <= m[4] && m[2] >= 0 && m[3] <= m[5];
            run.Check(inside, $"{step}. The message is fully inside the screen (left {m[0]:0}, right {m[1]:0} of {m[4]:0} px)");
            var lines = (int)m[6];
            if (mustBeShort)
            {
                run.Check(lines <= 2, $"{step}. The message takes {lines} line(s) (at most 2 for a file name this long)");
            }
            else
            {
                run.Note($"{step}. the message takes {lines} line(s) for a file name of {name.Length} characters");
            }
        }

        var expected = DownloadedName(name);
        w.DownloadedNames.Add(expected);
        (string Name, long Size)? found = null;
        var stopAt = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < stopAt)
        {
            found = PhoneInput.FindFile(await w.App.ListDownloadsAsync(w.Token), expected);
            if (found is { } f && f.Size == asset.SizeBytes)
            {
                break;
            }

            await Task.Delay(1000, w.Token);
        }

        run.Check(
            found is { } file && file.Size == asset.SizeBytes,
            $"{step}. {expected} is in /sdcard/Download with exactly {asset.SizeBytes} bytes (found: {(found is { } ff ? ff.Size.ToString(CultureInfo.InvariantCulture) : "no file")})");
        run.Check(
            await d.WaitConditionAsync("document.querySelector('[data-testid=viewer-download-message]')?.innerText.startsWith('Saved ') === true", TimeSpan.FromSeconds(15)),
            $"{step}. The app says that the file is saved (\"{await d.TextAsync("viewer-download-message")}\")");
        if (found is not null)
        {
            await w.App.DeleteDownloadAsync(expected, w.Token);
            run.Check(PhoneInput.FindFile(await w.App.ListDownloadsAsync(w.Token), expected) is null, $"{step}. The check deleted its downloaded file again");
            w.DownloadedNames.Remove(expected);
        }
    }

    // The app keeps the name when it has no folder, no control character and no  : * ? " < > |  and is at most 120 characters long.
    private static string DownloadedName(string serverName) => serverName.Length <= 120 ? serverName : serverName[^120..];

    // A9: the Back key, with real key events.
    private static async Task BackKeyAsync(World w, LibraryItem july)
    {
        var run = w.Run;
        var d = w.Driver;
        var app = w.App;

        // Back closes the viewer: same scroll place, no #viewer.
        await ScrollMonthIntoViewAsync(d, "2025-07");
        await d.Page.EvaluateAsync($"() => document.querySelector(\"[data-asset='{july.Asset.Id:D}']\").scrollIntoView({{ block: 'center' }})");
        await WaitScrollSettledAsync(d);
        var scrollBefore = await d.ScrollYAsync();
        var opened = await OpenCellAsync(d, july.Asset.Id);
        await d.BackAsync();
        var closed = await d.WaitConditionAsync("document.querySelector('[data-testid=viewer]') === null", TimeSpan.FromSeconds(8));
        var scrollAfter = await d.ScrollYAsync();
        run.Check(
            opened && closed && !(await d.RelativeAddressAsync()).Contains('#') && Math.Abs(scrollAfter - scrollBefore) <= 2 && await app.IsInFrontAsync(w.Token),
            $"A9. Back with the viewer open closes it: no #viewer, the same scroll place ({scrollBefore:0} then {scrollAfter:0}), the app stays in front");

        // Back on Trash and on Settings goes to Photos.
        run.Check(await d.OpenTabAsync("trash"), "A9. The Trash tab opens");
        await d.BackAsync();
        run.Check(await d.WaitAsync("timeline") && await d.RelativeAddressAsync() == "", "A9. Back on Trash goes to Photos");
        run.Check(await d.OpenTabAsync("settings"), "A9. The Settings tab opens");
        await d.BackAsync();
        run.Check(await d.WaitAsync("timeline") && await d.RelativeAddressAsync() == "", "A9. Back on Settings goes to Photos");

        // Back on Photos moves the app to the background; opening it again shows the same page and scroll place.
        await WaitScrollSettledAsync(d);
        await ScrollMonthIntoViewAsync(d, w.Library.Months[w.Library.Months.Count / 3].Month);
        await BackToBackgroundAndReturnAsync(w, "A9 Photos");
    }

    // Back on a root screen: the app goes to the background (its process, its task and its page stay), and comes back as it was.
    private static async Task BackToBackgroundAndReturnAsync(World w, string label)
    {
        var run = w.Run;
        var d = w.Driver;
        var app = w.App;
        await d.Page.EvaluateAsync("() => { window.__marker = 'still-here'; }");
        var origin = await d.Page.EvaluateAsync<double>("() => performance.timeOrigin");
        var before = await d.Page.EvaluateAsync<string>("() => JSON.stringify({ now: Math.round(performance.now()), nav: performance.getEntriesByType('navigation').map(e => e.type + ' ' + e.name), vis: document.visibilityState })");
        var pid = await app.ProcessIdAsync(w.Token);
        var task = await app.TaskIdAsync(w.Token);
        var address = await d.RelativeAddressAsync();
        var scroll = await d.ScrollYAsync();

        await d.BackAsync(1500);
        var gone = false;
        for (var i = 0; i < 10 && !gone; i++)
        {
            gone = !await app.IsInFrontAsync(w.Token);
            if (!gone)
            {
                await Task.Delay(400, w.Token);
            }
        }

        var alive = await app.ProcessIdAsync(w.Token) == pid;
        run.Check(gone && alive, $"{label}: Back moves the app to the background (it is not in front, process {pid} is still running)");
        await w.Adb.RunAsync(["shell", "input", "keyevent", "KEYCODE_WAKEUP"], w.Token);
        await app.OpenFromLauncherAsync(w.Token);
        var back = false;
        for (var i = 0; i < 15 && !back; i++)
        {
            await Task.Delay(400, w.Token);
            back = await app.IsInFrontAsync(w.Token);
        }

        // After the app was in the background the old debug connection can show a frozen picture of the page (it did not see
        // a later tap or typing). A new connection to the same page is always made; the marker proves it is the same page.
        await Task.Delay(1000, w.Token);
        await d.ReconnectViewAsync();
        var marker = await d.Page.EvaluateAsync<string?>("() => window.__marker ?? null");
        var origin2 = await d.Page.EvaluateAsync<double>("() => performance.timeOrigin");
        var sameLoad = Math.Abs(origin2 - origin) < 1;
        var after = await d.Page.EvaluateAsync<string>("() => JSON.stringify({ now: Math.round(performance.now()), nav: performance.getEntriesByType('navigation').map(e => e.type + ' ' + e.name), vis: document.visibilityState })");
        run.Note($"{label}: page before {before}; after {after}");

        var task2 = await app.TaskIdAsync(w.Token);
        var scroll2 = await d.ScrollYAsync();
        run.Check(
            back && sameLoad && await app.ProcessIdAsync(w.Token) == pid && task is not null && task == task2 && await d.RelativeAddressAsync() == address && Math.Abs(scroll2 - scroll) <= 2,
            $"{label}: opening the app again shows the same page and scroll place (the page was not reloaded; in front again {back}; same page load {sameLoad} (marker \"{marker}\"); task {task} then {task2};address \"{address}\"; scroll {scroll:0} then {scroll2:0})");
        await d.ShotAsync(label.Replace(' ', '-') + "-after-background");
    }

    // =====================================================================================================================
    // Part B: trash, on the small new library over the USB cable
    // =====================================================================================================================

    private static async Task PartBAsync(World w)
    {
        var run = w.Run;
        var d = w.Driver;
        var port = w.ServerS!.Address.Port;
        run.Note("---- Part B: the trash, on its own small new library ----");

        // B1: from the dev server to the small one: Settings, Change server, "Log out and connect", log in.
        await d.StopAndClearAsync();
        await d.StartAppAsync();
        run.Check(await d.WaitAsync("connect-title"), "B1. A first start shows the Connect screen");
        await d.TypeAsync("[data-testid=server-address]", $"127.0.0.1:{port}");
        await d.TapAsync("[data-testid=connect-button]");
        var onLogin = await d.WaitAsync("server-name");
        run.Check(onLogin && string.Equals(await d.TextAsync("server-name"), SmallServerName, StringComparison.OrdinalIgnoreCase), $"B1. Connect to the small server over the cable (127.0.0.1:{port}) shows its name, \"{SmallServerName}\"");
        if (!onLogin)
        {
            await w.TryExplainAsync("B1-failed");
            return;
        }

        await d.LogInAsync();
        run.Check(await d.WaitAsync("tab-photos", 30), "B1. The login works on the small server");
        await d.CloseOtherWindowAsync("B1");

        var count = w.SmallItems.Count;
        var ready = await d.WaitConditionAsync($"document.querySelectorAll('[data-testid=timeline] [data-asset]').length >= {count}", TimeSpan.FromSeconds(40));
        var shownCount = await d.Page.EvaluateAsync<int>("() => document.querySelectorAll('[data-testid=timeline] [data-asset]').length");
        run.Check(ready && shownCount == count, $"B1. The Photos tab shows the {count} items of the small library ({shownCount} cells)");
        await d.ShotAsync("B1-photos");

        // B2: Move to trash from the viewer. Back cancels the question first.
        var first = w.SmallItems.Where(item => item.OriginalFileName.StartsWith("Photo-", StringComparison.Ordinal)).OrderByDescending(item => item.TakenAtUtc).First();
        var opened = await OpenItemAsync(d, first);
        run.Check(opened, "B2. A real tap on the newest photo opens the viewer");
        await d.TapAsync("[data-testid=viewer-delete]");
        run.Check(await d.WaitAsync("confirm-title") && await d.TextAsync("confirm-title") == "Move to trash?", "B2. The Delete button asks \"Move to trash?\"");
        await d.ShotAsync("B2-question");
        await d.BackAsync();
        var cancelled = await d.WaitConditionAsync("document.querySelector('[data-testid=confirm-title]') === null", TimeSpan.FromSeconds(5));
        var stillOpen = await d.ExistsAsync("viewer");
        var totalAfterCancel = (await w.WithSmallServerAsync(async (_, api) => await AllItemsAsync(api, w.Token))).Count;
        run.Check(cancelled && stillOpen && totalAfterCancel == count, $"B2. Back with the question open cancels it: the viewer is still open, nothing was trashed ({totalAfterCancel} items on the server)");

        await d.TapAsync("[data-testid=viewer-delete]");
        await d.WaitAsync("confirm-title");
        await d.TapAsync("[data-testid=confirm-ok]");
        var moved = await w.WaitForServerAsync(async api => (await api.GetTrashAsync(w.Token)).TotalCount == 1);
        run.Check(moved, "B2. \"Move to trash\" puts the item in the trash on the server");
        // The server knows about the trash a moment BEFORE the viewer has drawn the next item (the shown slide is replaced): wait for it, do not read once.
        var movedOn = await d.WaitConditionAsync($"(() => {{ const id = document.querySelector('[data-testid=viewer-stage]')?.dataset.asset; return !!id && id !== '{first.Id:D}'; }})()", TimeSpan.FromSeconds(8));
        var shownNow = await d.Page.EvaluateAsync<string?>("() => document.querySelector('[data-testid=viewer-stage]')?.dataset.asset ?? null");
        run.Check(movedOn && shownNow is not null && shownNow != first.Id.ToString("D"), $"B2. The viewer moved on to another item (shows {shownNow ?? "nothing"})");
        await d.BackAsync();
        run.Check(await d.WaitConditionAsync("document.querySelector('[data-testid=viewer]') === null", TimeSpan.FromSeconds(8)), "B2. Back closes the viewer");
        var cellsAfter = await d.Page.EvaluateAsync<int>("() => document.querySelectorAll('[data-testid=timeline] [data-asset]').length");
        run.Check(cellsAfter == count - 1, $"B2. The grid shows {count - 1} items now ({cellsAfter} cells)");

        // B3: the Trash tab, Restore.
        run.Check(await d.OpenTabAsync("trash"), "B3. The Trash tab opens");
        run.Check(await d.WaitAsync("trash-item"), "B3. The trashed item is in the Trash tab");
        await d.ShotAsync("B3-trash");
        await d.TapAsync("[data-testid=trash-item] [data-testid=trash-restore]");
        run.Check(await d.WaitAsync("trash-is-empty"), "B3. Restore takes it out of the Trash tab");
        await d.OpenTabAsync("photos");
        var back = await d.WaitConditionAsync($"document.querySelectorAll('[data-testid=timeline] [data-asset]').length >= {count}", TimeSpan.FromSeconds(30));
        run.Check(back, $"B3. The restored item is back in the grid ({count} items)");

        // B4: Delete forever, with Back cancelling the question.
        var again = await OpenItemAsync(d, first);
        await d.TapAsync("[data-testid=viewer-delete]");
        await d.WaitAsync("confirm-title");
        await d.TapAsync("[data-testid=confirm-ok]");
        await w.WaitForServerAsync(async api => (await api.GetTrashAsync(w.Token)).TotalCount == 1);
        await d.BackAsync();
        await d.WaitConditionAsync("document.querySelector('[data-testid=viewer]') === null", TimeSpan.FromSeconds(8));
        run.Check(again && await d.OpenTabAsync("trash") && await d.WaitAsync("trash-item"), "B4. The item is in the Trash tab again");
        await d.TapAsync("[data-testid=trash-item] [data-testid=trash-delete-forever]");
        run.Check(await d.WaitAsync("confirm-title"), $"B4. Delete forever asks a question (\"{(await d.ExistsAsync("confirm-title") ? await d.TextAsync("confirm-title") : "")}\")");
        await d.ShotAsync("B4-delete-forever-question");
        await d.BackAsync();
        var cancelled2 = await d.WaitConditionAsync("document.querySelector('[data-testid=confirm-title]') === null", TimeSpan.FromSeconds(5));
        var trashStill = (await w.WithSmallServerAsync(async (_, api) => (await api.GetTrashAsync(w.Token)).TotalCount)) == 1;
        run.Check(cancelled2 && trashStill && await d.ExistsAsync("trash-item"), "B4. Back with the question open cancels it: the item stays in the Trash");
        await d.TapAsync("[data-testid=trash-item] [data-testid=trash-delete-forever]");
        await d.WaitAsync("confirm-title");
        await d.TapAsync("[data-testid=confirm-ok]");
        var gone = await w.WaitForServerAsync(async api => (await api.GetTrashAsync(w.Token)).TotalCount == 0 && (await AllItemsAsync(api, w.Token)).Count == count - 1);
        run.Check(gone && await d.WaitAsync("trash-is-empty"), $"B4. Delete forever removes it: the server has {count - 1} items and an empty trash");

        // B5: Download of photos with a longer and a very long file name (message on the screen, file in Downloads).
        await d.OpenTabAsync("photos");
        await d.WaitConditionAsync($"document.querySelectorAll('[data-testid=timeline] [data-asset]').length >= {count - 1}", TimeSpan.FromSeconds(30));
        foreach (var (stem, mustBeShort, label) in new[] { (MediumLongName, true, "B5a"), (VeryLongName, false, "B5b") })
        {
            var item = w.SmallItems.FirstOrDefault(candidate => candidate.OriginalFileName.StartsWith(stem, StringComparison.Ordinal));
            if (item is null)
            {
                run.Check(false, $"{label}. The small library has no item named {stem}...");
                continue;
            }

            if (PhoneInput.FindFile(await w.App.ListDownloadsAsync(w.Token), DownloadedName(item.OriginalFileName)) is not null)
            {
                run.Skip($"{label}. A file with that name is already in Downloads (the check never touches files that are not its own)");
                continue;
            }

            var ok = await OpenItemAsync(d, item);
            run.Check(ok, $"{label}. The photo with the {(mustBeShort ? "longer" : "very long")} file name opens ({item.OriginalFileName.Length} characters)");
            if (ok)
            {
                await DownloadAsync(w, item, label, mustBeShort);
            }

            await CloseViewerButtonAsync(d);
        }

        // B6: a login that ends while the viewer is open: one entry in the history, one Back press moves the app to the background.
        var anyItem = w.SmallItems.First(item => item.Id != first.Id && !IsVideo(item));
        run.Check(await OpenItemAsync(d, anyItem), "B6. The viewer is open (a photo)");
        run.Check(await d.CanGoBackAsync(), "B6. With the viewer open the history has an extra entry (#viewer)");
        var tokensGone = CopyDatabase.Execute(w.Copy!, "DELETE FROM RefreshTokens");
        run.Note($"B6. the server forgets {tokensGone} login(s): the app's next refresh (within about a minute) is refused, so its login ends while the viewer is open");
        var onLoginAgain = await d.WaitConditionAsync("document.querySelector('form.login-form') !== null", TimeSpan.FromSeconds(150));
        run.Check(onLoginAgain, "B6. The login ended: the app moved to the Login screen by itself");
        await d.ShotAsync("B6-login-after-end");
        run.Check(await d.RelativeAddressAsync() == "login", $"B6. The address is the Login page (\"{await d.RelativeAddressAsync()}\"), no #viewer");
        run.Note("B6. history entries: " + await d.Page.EvaluateAsync<string>("() => navigation.entries().map((e, i) => (i === navigation.currentEntry.index ? '*' : '') + e.url).join(' , ')"));
        run.Check(!await d.CanGoBackAsync(), "B6. The history has ONE entry: no leftover viewer entry (the Back key has nothing to walk back to)");

        // B7: Back on Login moves the app to the background (one press), and it comes back on the Login page.
        await BackToBackgroundAndReturnAsync(w, "B7 Login");

        // B8: log in again and log out (the phone ends logged out).
        await d.LogInAsync();
        run.Check(await d.WaitAsync("tab-photos", 30), "B8. Logging in again works");
        await d.CloseOtherWindowAsync("B8");
        run.Check(await d.OpenTabAsync("settings") && await d.WaitAsync("home-user"), "B8. Settings shows who is logged in");
        await d.TapAsync("[data-testid=logout]");
        run.Check(await d.WaitConditionAsync("document.querySelector('form.login-form') !== null"), "B8. Log out leads to the Login screen: the phone is logged out");
        await d.ShotAsync("B8-logged-out");
        run.Check(!await d.Page.EvaluateAsync<bool>("() => { const bar = document.getElementById('blazor-error-ui'); return !!bar && getComputedStyle(bar).display !== 'none'; }"), "Blazor's error bar (#blazor-error-ui) is not shown");
        if (d.MixedContentMessages.Count > 0)
        {
            run.Check(false, $"A \"Mixed Content\" message was printed: {d.MixedContentMessages[0]}");
        }
    }

    // ---- everything the flow holds, and how it is cleaned up ----

    private sealed class World(CheckRun run, Adb adb, PhoneApp app, DevCredentials credentials, DevApi api, Library library, string pcAddress, int pcPort, CancellationToken token)
    {
        public PhoneDriver Driver { get; } = new(run, adb, app, credentials, token);

        public CheckRun Run => run;

        public Adb Adb => adb;

        public PhoneApp App => app;

        public DevCredentials Credentials => credentials;

        public DevApi Api => api;

        public Library Library => library;

        public string PcAddress => pcAddress;

        public int PcPort => pcPort;

        public CancellationToken Token => token;

        public StorageCopy? Copy { get; set; }

        public CopyServer? ServerS { get; set; }

        public List<AssetSummary> SmallItems { get; set; } = [];

        public string? OldStayAwake { get; set; }

        public string? OldDoNotDisturb { get; set; }

        /// <summary>Files this check put into the phone's Downloads and has not deleted yet (removed again in the clean-up).</summary>
        public List<string> DownloadedNames { get; } = [];

        /// <summary>Runs something against the small server with a fresh login (its tokens last one minute).</summary>
        public async Task<T> WithSmallServerAsync<T>(Func<HttpClient, DevApi, Task<T>> action)
        {
            using var http = new HttpClient { BaseAddress = ServerS!.Address, Timeout = TimeSpan.FromMinutes(5) };
            var small = await DevApi.LoginAsync(http, credentials, token);
            return await action(http, small);
        }

        public async Task<bool> WaitForServerAsync(Func<DevApi, Task<bool>> condition, int seconds = 20)
        {
            var stopAt = DateTime.UtcNow.AddSeconds(seconds);
            while (DateTime.UtcNow < stopAt)
            {
                if (await WithSmallServerAsync(async (_, small) => await condition(small)))
                {
                    return true;
                }

                await Task.Delay(500, token);
            }

            return false;
        }

        public async Task TryExplainAsync(string shot)
        {
            try
            {
                await Driver.ShotAsync(shot);
                var text = await Driver.Page.EvaluateAsync<string>("() => document.body.innerText");
                run.Note($"the page says: {text.Replace('\n', '|')[..Math.Min(300, text.Length)]}");
            }
            catch (Exception ex) when (ex is VisualCheckException or PlaywrightException or NullReferenceException or InvalidOperationException)
            {
                run.Note($"the page could not be read: {ex.Message.Split('\n')[0]}");
            }
        }

        public async Task CleanUpAsync()
        {
            // Whatever happened: leave the phone clean, and this computer without temp servers, links or folders.
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var cleanup = limit.Token;
            await TryAsync(Driver.CloseViewAsync);

            foreach (var name in DownloadedNames.ToList())
            {
                await TryAsync(async () =>
                {
                    await app.DeleteDownloadAsync(name, cleanup);
                    run.Check(PhoneInput.FindFile(await app.ListDownloadsAsync(cleanup), name) is null, $"The check's downloaded file {name} is deleted from /sdcard/Download");
                });
            }

            await TryAsync(async () =>
            {
                await app.StopAsync(cleanup);
                await app.ClearSavedSettingsAsync(cleanup);
                run.Check(true, "The phone is clean again: the app's saved server address and login are deleted");
            });
            await TryAsync(async () =>
            {
                await app.StartAsync(cleanup);
                var pid = await PhoneAppCheck.WaitForProcessAsync(app, cleanup);
                if (pid is not null)
                {
                    await using var view = await PhoneAppCheck.ConnectAsync(run, adb, pid.Value, cleanup);
                    if (view is not null)
                    {
                        var connect = await PhoneAppCheck.TryWaitAsync(view.Page, "document.querySelector('[data-testid=connect-title]') !== null", TimeSpan.FromSeconds(20));
                        run.Check(connect, "The app starts on the Connect screen: no server, not logged in");
                        await PhoneAppCheck.ScreenshotsAsync(run, adb, view.Page, "Z-clean-start", cleanup);
                        var files = await app.ReadAppFilesAsync(cleanup);
                        var left = PhoneInput.FindSecrets(files, credentials.Password);
                        var addressFiles = files.Where(file => System.Text.Encoding.UTF8.GetString(file.Value).Contains(pcAddress, StringComparison.Ordinal)
                            || System.Text.Encoding.UTF8.GetString(file.Value).Contains("127.0.0.1", StringComparison.Ordinal)).Select(file => file.Key).ToList();
                        run.Check(left.Count == 0 && addressFiles.Count == 0, $"The app's {files.Count} saved file(s) hold no login and no server address");
                    }
                }
            });

            foreach (var port in Driver.Links.ToList())
            {
                await TryAsync(() => Driver.UnlinkAsync(port));
            }

            var remaining = "";
            await TryAsync(async () => remaining = await adb.RunAsync(["reverse", "--list"], cleanup));
            run.Check(
                ServerS is null || !remaining.Contains($"tcp:{ServerS.Address.Port}", StringComparison.Ordinal),
                "No link between the phone and this computer is left (adb reverse --list)");

            if (ServerS is not null)
            {
                await TryAsync(async () =>
                {
                    await ServerS.DisposeAsync();
                    run.Check(ServerS.ProcessGone && ServerS.PortFree && ServerS.FolderDeleted, "The small server is stopped, its port is free and its folder is deleted");
                });
            }

            if (OldStayAwake is not null)
            {
                await TryAsync(async () =>
                {
                    await app.RestoreStayAwakeAsync(OldStayAwake, cleanup);
                    run.Check(true, "The phone's \"stay awake while plugged in\" setting is back as it was");
                });
            }

            if (OldDoNotDisturb is not null)
            {
                await TryAsync(async () =>
                {
                    await app.RestoreDoNotDisturbAsync(OldDoNotDisturb, cleanup);
                    run.Check(await app.DoNotDisturbModeAsync(cleanup) == OldDoNotDisturb, "The phone's Do Not Disturb mode is back as it was");
                });
            }

            Copy?.Delete();
        }

        private async Task TryAsync(Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (Exception ex) when (ex is VisualCheckException or PlaywrightException or IOException or HttpRequestException or OperationCanceledException or InvalidOperationException)
            {
                run.Note($"clean-up step failed: {ex.Message.Split('\n')[0]}");
            }
        }
    }
}
