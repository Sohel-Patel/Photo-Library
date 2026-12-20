using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.Playwright;
using PhotoLibrary.Contracts.Assets;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 2.6: the trash, at desktop (1280 x 800, mouse and keys) and phone size (390 x 844, touch). It DELETES things, so
/// it never touches the dev library: each size runs on its own fresh temporary COPY of <c>.devdata</c> with its own
/// server (<see cref="CopyServer"/>), both deleted at the end. The dev server (port of <c>--server</c>) is only needed
/// for the dev login; the dev library's files are listed before and after, and must be the same.
/// <list type="number">
/// <item>0. Before the server starts (SQLite on the copy): one item is 31 days in the trash, one has a "delete forever
///   note" and its original is already gone (a power cut after step 3). The first pass at start finishes both.</item>
/// <item>1. Delete in the viewer: the question (focus on Cancel, Cancel, Esc or a tap beside it, confirm), a photo, a
///   video, the only item of a month, the oldest item.</item>
/// <item>2. The Trash page: the items, "days left", thumbnails, top-bar link, and "Show more" (pages of 5).</item>
/// <item>3. Restore. 4. Delete forever (files and row gone, storage sum down). 4b. (task 3.6) the photo stays deleted: its
///   fingerprint is saved, <c>assets/check</c> says "deleted", the same file gets 409, "forget" makes it missing again, the
///   upload works and the photo is back in the grid; step 0 also checks the fingerprints of the two items removed at start.
///   5. Empty trash.</item>
/// <item>6. No console errors. 7. <c>.devdata</c> untouched, no temp folder or port left behind.</item>
/// </list>
/// </summary>
public sealed class TrashCheck : IVisualCheck
{
    public string Name => "2.6";

    public string Description =>
        "Trash on temp copies of .devdata: removal at start, Delete in the viewer (photo, video, month ends), Trash page, Show more, Restore, Delete forever, Empty trash, desktop and phone";

    // Small pages, so that "Show more" appears with a few items in the trash (the dev library is small).
    private const int PageSize = 5;

    private sealed record Size(string Name, int Width, int Height, bool IsMobile);

    private sealed record Item(string Month, AssetSummary Asset)
    {
        public string Id => Asset.Id.ToString("D");

        public bool IsVideo => Asset.Type == "Video";

        public string Name => Asset.OriginalFileName;
    }

    /// <summary>A row of the copy's Assets table (read with SQLite).</summary>
    private sealed record DbRow(string Id, string RelativePath, long SizeBytes, string Sha256 = "");

    private sealed record StartupCase(DbRow Due, DbRow PowerCut, long VisibleBefore, string LibraryListing);

    private sealed class Ctx(CheckRun run, IPage page, Size size, DevApi api, DevApi adminApi, HttpClient http, CopyServer server, CancellationToken cancellationToken)
    {
        public CheckRun Run => run;

        public IPage Page => page;

        public Size Size => size;

        public DevApi Api => api;

        /// <summary>The dev admin's login, only for <c>admin/...</c> calls (the library report).</summary>
        public DevApi AdminApi => adminApi;

        public HttpClient Http => http;

        public CopyServer Server => server;

        public StorageCopy Copy => server.Copy;

        public CancellationToken Token => cancellationToken;

        public bool Phone => size.IsMobile;

        /// <summary>What was moved to the trash in the viewer, in that order.</summary>
        public List<Item> MovedInViewer { get; } = [];

        /// <summary>What was moved to the trash by the API (to fill the trash up quickly), in that order.</summary>
        public List<Item> MovedByApi { get; } = [];

        public void Check(bool ok, string step) => run.Check(ok, $"[{size.Name}] {step}");

        public string Url(string path) => new Uri(server.Address, path.TrimStart('/')).AbsoluteUri;
    }

    public async Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken)
    {
        var repoRoot = TempServer.FindRepoRoot(AppContext.BaseDirectory);
        var devLibrary = Path.Combine(repoRoot, ".devdata");
        var libraryBefore = TimelineCheck.DescribeFiles(Path.Combine(devLibrary, "library"));
        var thumbsBefore = TimelineCheck.DescribeFiles(Path.Combine(devLibrary, "thumbs"));

        var leftovers = StorageCopy.DeleteLeftovers(StorageCopy.DefaultParent);
        if (leftovers > 0)
        {
            run.Note($"deleted {leftovers} leftover temp folder(s) of an earlier run that crashed");
        }

        await RunSizeAsync(run, repoRoot, devLibrary, new Size("desktop", 1280, 800, false), cancellationToken);
        await RunSizeAsync(run, repoRoot, devLibrary, new Size("phone", 390, 844, true), cancellationToken);

        run.CheckBrowserErrors();
        run.Check(StorageCopy.FindLeftovers(StorageCopy.DefaultParent).Count == 0, "no temp copy of .devdata is left behind");
        run.Check(TimelineCheck.DescribeFiles(Path.Combine(devLibrary, "library")) == libraryBefore,
            ".devdata is untouched: the list of files (name, size, date) in .devdata/library is the same as before");
        run.Check(TimelineCheck.DescribeFiles(Path.Combine(devLibrary, "thumbs")) == thumbsBefore,
            ".devdata is untouched: the list of files (name, size, date) in .devdata/thumbs is the same as before");
    }

    // One size: a fresh copy, a fresh server on it, all the steps, then everything is stopped and deleted.
    private static async Task RunSizeAsync(CheckRun run, string repoRoot, string devLibrary, Size size, CancellationToken cancellationToken)
    {
        var copy = await StorageCopy.CreateAsync(devLibrary, StorageCopy.DefaultParent, StorageCopy.PrefixOfCheck26, cancellationToken);
        run.Note($"[{size.Name}] copied the dev library ({copy.Files} files, {copy.Bytes / 1024.0 / 1024.0:0.0} MB) to {copy.Folder}");

        CopyServer? server = null;
        try
        {
            var startup = PrepareStartupCase(run, size, copy);
            if (startup is null)
            {
                return;
            }

            server = await CopyServer.StartAsync(repoRoot, copy, ["--AssetPageSize", PageSize.ToString(CultureInfo.InvariantCulture)], cancellationToken);
            run.Note($"[{size.Name}] the copy server runs at {server.Address} (Development, this computer only)");

            using var http = new HttpClient { BaseAddress = server.Address };
            var api = await DevApi.LoginAsync(http, run.Credentials, cancellationToken);
            var adminApi = await DevApi.LoginAsAdminAsync(server.Address, run.Credentials, cancellationToken);
            var page = await run.NewPageAsync(size.Width, size.Height, size.IsMobile);
            var c = new Ctx(run, page, size, api, adminApi, http, server, cancellationToken);

            await StartupStepAsync(c, startup);
            await PageLogin.LoginAsync(run, page, server.Address);

            if (!await ViewerStepsAsync(c))
            {
                return;
            }

            await TrashPageStepAsync(c);
            await RestoreStepAsync(c);
            await DeleteForeverStepAsync(c);
            await EmptyTrashStepAsync(c);
        }
        catch (VisualCheckException ex)
        {
            run.Check(false, $"[{size.Name}] {ex.Message}");
        }
        finally
        {
            if (server is null)
            {
                run.Check(copy.Delete(), $"[{size.Name}] the temp folder is deleted");
            }
            else
            {
                await server.DisposeAsync();
                run.Check(server.ProcessGone, $"[{size.Name}] the copy server stopped (its process tree is gone)");
                run.Check(server.PortFree, $"[{size.Name}] port {server.Address.Port} is free again");
                run.Check(server.FolderDeleted && !Directory.Exists(copy.Folder), $"[{size.Name}] the temp folder (copy of .devdata) is deleted");
            }
        }
    }

    // ---- 0. Before the server starts: removal after 30 days, and a power cut in the middle of "delete forever" ----

    private static StartupCase? PrepareStartupCase(CheckRun run, Size size, StorageCopy copy)
    {
        var visibleBefore = Scalar(copy, "SELECT COUNT(*) FROM Assets WHERE DeletedAtUtc IS NULL");

        // Two photos of the busiest month, with their original and both thumbnails on disk.
        var candidates = new List<(string Month, DbRow Row)>();
        using (var connection = Open(copy, write: false))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "SELECT Id, RelativePath, SizeBytes, strftime('%Y-%m', TakenAtLocal), Sha256 FROM Assets " +
                "WHERE DeletedAtUtc IS NULL AND Type = 'Photo' AND ThumbStatus = 'Ready'";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var row = new DbRow(Guid.Parse(reader.GetString(0)).ToString("D"), reader.GetString(1), reader.GetInt64(2), reader.GetString(4));
                if (File.Exists(OriginalPath(copy, row)) && File.Exists(ThumbPath(copy, row.Id, "small")) && File.Exists(ThumbPath(copy, row.Id, "preview")))
                {
                    candidates.Add((reader.GetString(3), row));
                }
            }
        }

        var group = candidates.GroupBy(candidate => candidate.Month).OrderByDescending(g => g.Count()).FirstOrDefault();
        if (group is null || group.Count() < 2)
        {
            run.Check(false, $"[{size.Name}] the dev library has a month with two photos that have thumbnails (to try the removal at start)");
            return null;
        }

        var due = group.ElementAt(0).Row;
        var powerCut = group.ElementAt(1).Row;

        // Due: in the trash for 31 days. PowerCut: marked "delete forever" and its original is already gone.
        var thirtyOneDaysAgo = SqlDate(DateTime.UtcNow.AddDays(-31));
        var twoDaysAgo = SqlDate(DateTime.UtcNow.AddDays(-2));
        var yesterday = SqlDate(DateTime.UtcNow.AddDays(-1));
        Execute(copy, "UPDATE Assets SET DeletedAtUtc = $at WHERE lower(Id) = $id", ("$at", thirtyOneDaysAgo), ("$id", due.Id));
        Execute(copy, "UPDATE Assets SET DeletedAtUtc = $at, PurgeRequestedAtUtc = $note WHERE lower(Id) = $id",
            ("$at", twoDaysAgo), ("$note", yesterday), ("$id", powerCut.Id));
        File.Delete(OriginalPath(copy, powerCut));

        run.Note($"[{size.Name}] before the start: {due.RelativePath} is 31 days in the trash; {powerCut.RelativePath} is marked and its original is deleted by hand");
        return new StartupCase(due, powerCut, visibleBefore, TimelineCheck.DescribeFiles(Path.Combine(copy.StorageRoot, "library")));
    }

    private static async Task StartupStepAsync(Ctx c, StartupCase s)
    {
        var line = c.Server.ReadLog().FirstOrDefault(l => l.Contains("Trash purge finished", StringComparison.Ordinal));
        c.Run.Note($"[{c.Size.Name}] first pass at start: {(line is null ? "(no log line found)" : line.Trim())}");

        c.Check(!File.Exists(OriginalPath(c.Copy, s.Due)), "start: the original of the item that was 31 days in the trash is deleted");
        c.Check(!File.Exists(ThumbPath(c.Copy, s.Due.Id, "small")) && !File.Exists(ThumbPath(c.Copy, s.Due.Id, "preview")),
            "start: its two thumbnails are deleted");
        c.Check(!RowExists(c.Copy, s.Due.Id), "start: its database row is deleted");
        c.Check(!File.Exists(ThumbPath(c.Copy, s.PowerCut.Id, "small")) && !File.Exists(ThumbPath(c.Copy, s.PowerCut.Id, "preview")),
            "start: the item with the note (power cut after its original went): its two thumbnails are deleted");
        c.Check(!RowExists(c.Copy, s.PowerCut.Id), "start: its database row is deleted, too");

        var expected = string.Join("\n", s.LibraryListing.Split('\n').Where(l => !l.StartsWith(OriginalPath(c.Copy, s.Due) + "|", StringComparison.OrdinalIgnoreCase)));
        c.Check(TimelineCheck.DescribeFiles(Path.Combine(c.Copy.StorageRoot, "library")) == expected,
            "start: no other file in library/ changed (name, size, date)");

        // Task 3.6: both items that went at the start (the 30-day removal and the power-cut one) are remembered.
        foreach (var (label, row) in new[] { ("the item that was 31 days in the trash", s.Due), ("the power-cut item", s.PowerCut) })
        {
            c.Check(Scalar(c.Copy, "SELECT COUNT(*) FROM DeletedFingerprints WHERE Sha256 = $hash", ("$hash", row.Sha256)) == 1,
                $"start: {label} has its fingerprint saved (the photo will not be backed up again)");
        }

        var startAnswer = await c.Api.CheckAssetsAsync([s.Due.Sha256, s.PowerCut.Sha256], c.Token);
        c.Check(startAnswer.Missing.Count == 0 && startAnswer.DeletedOnServer.OrderBy(h => h).SequenceEqual(new[] { s.Due.Sha256, s.PowerCut.Sha256 }.OrderBy(h => h)),
            "start: assets/check lists both under deletedOnServer and none as missing");

        var buckets = await c.Api.GetBucketsAsync(c.Token);
        c.Check(buckets.Sum(b => b.Count) == s.VisibleBefore - 2,
            $"start: the timeline has {s.VisibleBefore - 2} items, two fewer than before ({buckets.Sum(b => b.Count)})");
    }

    // ---- 1. Delete in the viewer ----

    // Returns false when the library is too small for the rest of the steps.
    private static async Task<bool> ViewerStepsAsync(Ctx c)
    {
        var order = await LoadOrderAsync(c);
        c.Run.Note($"[{c.Size.Name}] the copy has {order.Count} items in {order.Select(i => i.Month).Distinct().Count()} months, {order.Count(i => i.IsVideo)} video(s)");

        var bigMonth = order.GroupBy(i => i.Month).OrderByDescending(g => g.Count()).First().Key;
        var inBigMonth = order.Where(i => i.Month == bigMonth).ToList();
        var photoIndex = inBigMonth.FindIndex(i => !i.IsVideo && inBigMonth.IndexOf(i) < inBigMonth.Count - 1);
        var readyPhotos = order.Count(i => !i.IsVideo && i.Asset.ThumbStatus == "Ready");
        if (order.Count < 14 || inBigMonth.Count < 3 || photoIndex < 0 || readyPhotos < 7)
        {
            c.Check(false, "the dev library is big enough for this check (14 items, a month with 3, 7 photos with thumbnails: upload some first)");
            return false;
        }

        await LoadGridAsync(c);

        // a) A photo in a month with other items: question, Cancel, dismiss, then Move to trash.
        var photo = inBigMonth[photoIndex];
        var next = order[order.IndexOf(photo) + 1];
        await OpenCellAsync(c, photo);

        var monthCountBefore = await MonthCountAsync(c, photo.Month);
        await AskDeleteAsync(c, useKey: !c.Phone);
        c.Check(await Text(c, "confirm-title") == "Move to trash?", $"viewer: {(c.Phone ? "the Delete button" : "the Delete key")} asks \"Move to trash?\"");
        c.Check(await FocusIsOnCancelAsync(c), "viewer: the focus is on Cancel (the safe button)");
        var colour = await ConfirmButtonColourAsync(c);
        c.Check(colour is { B: var b, R: var r, G: var g } && b > r + 60 && b > g, $"viewer: the \"Move to trash\" button is blue (rgb {colour})");
        await c.Run.ScreenshotAsync(c.Page, $"1-question-{c.Size.Name}.png");

        await Press(c, c.Page.GetByTestId("confirm-cancel"));
        c.Check(await WaitUntilAsync(async () => !await DialogIsOpenAsync(c)) && await ShownIdAsync(c) == photo.Id,
            "viewer: Cancel closes the question, the viewer stays on the same photo");
        c.Check((await c.Api.GetTrashAsync(c.Token)).TotalCount == 0, "viewer: after Cancel nothing is in the trash");

        await AskDeleteAsync(c, useKey: false);
        await DismissDialogAsync(c);
        c.Check(await WaitUntilAsync(async () => !await DialogIsOpenAsync(c)) && await ViewerIsOpenAsync(c) && await ShownIdAsync(c) == photo.Id,
            $"viewer: {(c.Phone ? "a tap beside the question" : "Esc")} closes only the question, the viewer stays");
        c.Check((await c.Api.GetTrashAsync(c.Token)).TotalCount == 0, "viewer: after that nothing is in the trash either");

        await AskDeleteAsync(c, useKey: false);
        await Press(c, c.Page.GetByTestId("confirm-ok"));
        c.Check(await WaitUntilAsync(async () => await ShownIdAsync(c) == next.Id, 15), $"viewer: Move to trash shows the next item ({next.Name})");
        c.MovedInViewer.Add(photo);
        c.Check(await WaitUntilAsync(async () => await MonthCountAsync(c, photo.Month) == monthCountBefore - 1),
            $"viewer: the month count went down by 1 ({monthCountBefore} to {await MonthCountAsync(c, photo.Month)})");
        await c.Run.ScreenshotAsync(c.Page, $"1-after-delete-{c.Size.Name}.png");
        await CloseViewerAsync(c);
        c.Check(await WaitGridMatchesAsync(c, photo.Month), "viewer: after closing, the grid matches the server (months, counts, the month's cells), the cell is gone");
        c.Check(await c.Page.Locator($"[data-testid=timeline] [data-asset='{photo.Id}']").CountAsync() == 0, "viewer: the deleted photo has no cell any more");

        // b) A video (it plays while it is deleted).
        order = await LoadOrderAsync(c);
        var video = order.FirstOrDefault(i => i.IsVideo);
        if (video is null)
        {
            c.Run.Skip($"[{c.Size.Name}] viewer: Delete on a video: the dev library has no video");
        }
        else
        {
            var at = order.IndexOf(video);
            var neighbour = at + 1 < order.Count ? order[at + 1] : order[at - 1];
            await OpenCellAsync(c, video);
            var ready = await TimelineCheck.WaitUntilAsync(c.Page,
                "() => { const v = document.querySelector('[data-testid=viewer-video]'); return !!v && v.readyState >= 1; }", timeoutSeconds: 30);
            c.Check(ready, "video: the video is open and has loaded its length");
            await c.Page.EvaluateAsync("async () => { const v = document.querySelector('[data-testid=viewer-video]'); v.muted = true; await v.play(); }");
            c.Check(await TimelineCheck.WaitUntilAsync(c.Page, "() => document.querySelector('[data-testid=viewer-video]').currentTime > 0.2", timeoutSeconds: 20),
                "video: it is playing");

            await AskDeleteAsync(c, useKey: false);
            await Press(c, c.Page.GetByTestId("confirm-ok"));
            c.Check(await WaitUntilAsync(async () => await ShownIdAsync(c) == neighbour.Id, 15),
                $"video: Move to trash on a playing video shows the neighbour ({neighbour.Name})");
            c.MovedInViewer.Add(video);
            await CloseViewerAsync(c);
            c.Check(await WaitGridMatchesAsync(c, video.Month), "video: after closing, the grid matches the server");
            c.Check(await c.Page.Locator($"[data-testid=timeline] [data-asset='{video.Id}']").CountAsync() == 0, "video: the video's cell is gone");
        }

        // c) The only item of a month: the month's header goes away.
        order = await LoadOrderAsync(c);
        var oldestMonth = order[^1].Month;
        var single = order.GroupBy(i => i.Month).FirstOrDefault(g => g.Count() == 1 && g.Key != oldestMonth)?.First();
        if (single is null)
        {
            c.Run.Skip($"[{c.Size.Name}] month end: no month with exactly one item (other than the oldest month)");
        }
        else
        {
            var at = order.IndexOf(single);
            var neighbour = at + 1 < order.Count ? order[at + 1] : order[at - 1];
            await OpenCellAsync(c, single);
            await AskDeleteAsync(c, useKey: !c.Phone);
            await Press(c, c.Page.GetByTestId("confirm-ok"));
            c.Check(await WaitUntilAsync(async () => await ShownIdAsync(c) == neighbour.Id, 15), $"month end: the viewer shows the neighbour ({neighbour.Name})");
            c.MovedInViewer.Add(single);
            c.Check(await WaitUntilAsync(async () => await c.Page.Locator($"[data-testid=timeline] [data-month='{single.Month}']").CountAsync() == 0),
                $"month end: the only item of {single.Month} is gone, and so is its month header");
            await CloseViewerAsync(c);
            c.Check(await WaitGridMatchesAsync(c), "month end: after closing, the months and counts match the server");
        }

        // d) The oldest item: the viewer shows the previous one.
        order = await LoadOrderAsync(c);
        var oldest = order[^1];
        var previous = order[^2];
        await OpenCellAsync(c, oldest);
        c.Check(await c.Page.GetByTestId("viewer-next").CountAsync() == 0, "oldest: the oldest item has no Next button");
        await AskDeleteAsync(c, useKey: !c.Phone);
        await Press(c, c.Page.GetByTestId("confirm-ok"));
        c.Check(await WaitUntilAsync(async () => await ShownIdAsync(c) == previous.Id, 15), $"oldest: the viewer shows the previous item ({previous.Name})");
        c.MovedInViewer.Add(oldest);
        await CloseViewerAsync(c);
        c.Check(await WaitGridMatchesAsync(c, oldest.Month, previous.Month), "oldest: after closing, the grid matches the server");

        var trash = await c.Api.GetTrashAsync(c.Token);
        c.Check(trash.TotalCount == c.MovedInViewer.Count, $"viewer: the server has {c.MovedInViewer.Count} items in the trash (has {trash.TotalCount})");
        return true;
    }

    // ---- 2. The Trash page, and "Show more" ----

    private static async Task TrashPageStepAsync(Ctx c)
    {
        await Press(c, c.Page.GetByTestId("nav-trash"));
        await c.Page.WaitForURLAsync("**/trash", new PageWaitForURLOptions { Timeout = 15_000 });
        var count = c.MovedInViewer.Count;
        var shown = await TimelineCheck.WaitUntilCountAsync(c.Page.GetByTestId("trash-item"), count, timeoutSeconds: 20);
        c.Check(shown, $"trash page: the top-bar link opens it, and it shows the {count} deleted items");

        c.Check(await c.Page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Trash" }).CountAsync() == 1, "trash page: the heading is \"Trash\"");
        c.Check(await c.Page.Locator("[data-testid=server-chip], [data-testid=server-off-box], .calm-box").CountAsync() == 0,
            "trash page: the web app has no \"Server is on / off\" chip and no calm box (only the phone app has them)");
        c.Check((await ClassOfAsync(c, "nav-trash")).Contains("active") && !(await ClassOfAsync(c, "nav-photos")).Contains("active"),
            "trash page: the \"Trash\" link is marked as the current page");
        c.Check(await Text(c, "trash-count") == $"{count} items", $"trash page: it says \"{count} items\" (says \"{await Text(c, "trash-count")}\")");
        var note = await Text(c, "trash-note");
        c.Check(Regex.IsMatch(note, @"^Items are deleted forever \d+ days after you move them here\.$"), $"trash page: the explanation (\"{note}\")");

        var expected = c.MovedInViewer.AsEnumerable().Reverse().Select(i => i.Id).ToList();
        c.Check((await TrashIdsAsync(c)).SequenceEqual(expected), "trash page: newest deleted first (the order they were deleted in, backwards)");

        var days = await c.Page.GetByTestId("trash-days-left").AllTextContentsAsync();
        c.Check(days.Count == count && days.All(d => Regex.IsMatch(d.Trim(), @"^(29|30) days left$")), $"trash page: every item says it has 29 or 30 days left ({string.Join(", ", days.Select(d => d.Trim()).Distinct())})");

        c.Check(await ScrollThumbnailsIntoViewAndWaitAsync(c), "trash page: every thumbnail has loaded");
        var videos = c.MovedInViewer.Count(i => i.IsVideo);
        var videoCells = await c.Page.GetByTestId("trash-cell-video").CountAsync() + await c.Page.GetByTestId("trash-cell-video-poster").CountAsync();
        c.Check(videoCells == videos, $"trash page: {videos} video item(s) show a poster with a play badge or the grey play icon (shows {videoCells})");
        c.Check(await c.Page.GetByTestId("trash-show-more").CountAsync() == 0, $"trash page: no \"Show more\" with {count} items (a page has {PageSize})");
        c.Check(await HasNoSidewaysScrollAsync(c), "trash page: no sideways scroll");

        if (c.Phone)
        {
            c.Check(await c.Page.EvaluateAsync<bool>(
                "() => ['nav-photos','nav-trash'].every(id => { const r = document.querySelector(`[data-testid=${id}]`).getBoundingClientRect(); return r.left >= 0 && r.right <= innerWidth && r.height > 0; })"),
                "trash page: both top-bar links are fully on the screen");
            c.Check(await c.Page.EvaluateAsync<bool>(
                "() => [...document.querySelectorAll('[data-testid=trash-restore], [data-testid=trash-delete-forever]')].every(b => { const r = b.getBoundingClientRect(); return r.height >= 43.5 && r.width >= 43.5; })"),
                "trash page: Restore and Delete forever are at least 44 px big (finger size)");
        }

        // Fill the trash with the API: 7 items, so that the second page exists (a page has 5).
        var order = await LoadOrderAsync(c);
        var more = order.Where(i => !i.IsVideo && i.Asset.ThumbStatus == "Ready").TakeLast(3).ToList();
        foreach (var item in more)
        {
            await c.Api.MoveToTrashAsync(item.Asset.Id, c.Token);
            c.MovedByApi.Add(item);
        }

        await c.Page.ReloadAsync();
        var firstPage = await TimelineCheck.WaitUntilCountAsync(c.Page.GetByTestId("trash-item"), PageSize, timeoutSeconds: 20);
        var total = count + more.Count;
        var (all, serverTotal) = await c.Api.GetTrashAsync(c.Token);
        c.Check(firstPage && serverTotal == total, $"show more: after {more.Count} more items the page shows one page of {PageSize} (the server has {serverTotal})");
        c.Check(await Text(c, "trash-count") == $"{total} items", $"show more: the count says \"{total} items\"");
        c.Check((await TrashIdsAsync(c)).SequenceEqual(all.Take(PageSize).Select(t => t.Asset.Id.ToString("D"))), "show more: the first page is the newest 5, as the server lists them");
        c.Check(await c.Page.GetByTestId("trash-show-more").CountAsync() == 1, "show more: a \"Show more\" button is there");
        await ScrollThumbnailsIntoViewAndWaitAsync(c);
        await c.Run.ScreenshotAsync(c.Page, $"2-trash-{c.Size.Name}.png");

        await c.Page.GetByTestId("trash-show-more").ScrollIntoViewIfNeededAsync();
        await Press(c, c.Page.GetByTestId("trash-show-more"));
        c.Check(await TimelineCheck.WaitUntilCountAsync(c.Page.GetByTestId("trash-item"), total, timeoutSeconds: 20), $"show more: pressing it shows all {total} items");
        var ids = await TrashIdsAsync(c);
        c.Check(ids.SequenceEqual(all.Select(t => t.Asset.Id.ToString("D"))) && ids.Distinct().Count() == total, "show more: the list is the server's list, in order, with no item twice");
        c.Check(await c.Page.GetByTestId("trash-show-more").CountAsync() == 0, "show more: the button is gone when there is no next page");
        await c.Run.ScreenshotAsync(c.Page, $"2-trash-all-{c.Size.Name}.png", fullPage: true);
    }

    // ---- 3. Restore ----

    private static async Task RestoreStepAsync(Ctx c)
    {
        var item = c.MovedInViewer[0];
        var before = (await TrashIdsAsync(c)).Count;
        await Press(c, c.Page.Locator($"[data-testid=trash-item][data-asset='{item.Id}']").GetByTestId("trash-restore"));
        var gone = await TimelineCheck.WaitUntilCountAsync(c.Page.Locator($"[data-testid=trash-item][data-asset='{item.Id}']"), 0, timeoutSeconds: 15);
        c.Check(gone && await Text(c, "trash-count") == $"{before - 1} items", $"restore: \"{item.Name}\" leaves the trash page and the count says \"{before - 1} items\"");
        c.Check((await c.Api.GetTrashAsync(c.Token)).Items.All(t => t.Asset.Id != item.Asset.Id), "restore: the server's trash does not have it any more");

        await Press(c, c.Page.GetByTestId("nav-photos"));
        await c.Page.WaitForURLAsync(url => !url.EndsWith("/trash", StringComparison.Ordinal), new PageWaitForURLOptions { Timeout = 15_000 });
        await c.Page.Locator("[data-testid=timeline] [data-testid=month]").First.WaitForAsync(new LocatorWaitForOptions { Timeout = 20_000 });
        await c.Page.Locator($"[data-month='{item.Month}']").ScrollIntoViewIfNeededAsync();
        c.Check(await TimelineCheck.WaitUntilCountAsync(c.Page.Locator($"[data-testid=timeline] [data-asset='{item.Id}']"), 1, timeoutSeconds: 20),
            "restore: the photo is back in the grid, in its month");
        c.Check(await WaitGridMatchesAsync(c, item.Month), "restore: the months and the counts match the server again");
        await c.Run.ScreenshotAsync(c.Page, $"3-restored-{c.Size.Name}.png");
    }

    // ---- 4. Delete forever ----

    private static async Task DeleteForeverStepAsync(Ctx c)
    {
        var item = c.MovedByApi[0];
        var row = ReadRow(c.Copy, item.Id);
        var original = OriginalPath(c.Copy, row);
        var sumBefore = Scalar(c.Copy, "SELECT COALESCE(SUM(SizeBytes), 0) FROM Assets");
        var originalBytes = File.Exists(original) ? await File.ReadAllBytesAsync(original, c.Token) : []; // for the forget step: the very same file
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(originalBytes));
        c.Check(File.Exists(original) && File.Exists(ThumbPath(c.Copy, item.Id, "small")), $"delete forever: \"{item.Name}\" has its original and thumbnails on disk before");

        await Press(c, c.Page.GetByTestId("nav-trash"));
        var cell = c.Page.Locator($"[data-testid=trash-item][data-asset='{item.Id}']");
        await TimelineCheck.WaitUntilCountAsync(cell, 1, timeoutSeconds: 20);
        await cell.GetByTestId("trash-delete-forever").ScrollIntoViewIfNeededAsync();
        await Press(c, cell.GetByTestId("trash-delete-forever"));

        c.Check(await WaitUntilAsync(() => DialogIsOpenAsync(c)) && await Text(c, "confirm-title") == "Delete forever?", "delete forever: the question \"Delete forever?\" appears");
        c.Check(await FocusIsOnCancelAsync(c), "delete forever: the focus is on Cancel");
        var question = await Text(c, "confirm-message");
        c.Check(question == "This photo will be deleted from the server. It will not be backed up again from your phone. This cannot be undone.", $"delete forever: the question says it will not be backed up again (\"{question}\")");
        var colour = await ConfirmButtonColourAsync(c);
        c.Check(colour is { R: var r, G: var g, B: var b } && r > g + 80 && r > b + 80, $"delete forever: the \"Delete forever\" button is red (rgb {colour})");
        await c.Run.ScreenshotAsync(c.Page, $"4-question-{c.Size.Name}.png");

        await Press(c, c.Page.GetByTestId("confirm-cancel"));
        c.Check(await WaitUntilAsync(async () => !await DialogIsOpenAsync(c)) && await cell.CountAsync() == 1 && File.Exists(original),
            "delete forever: Cancel changes nothing (the item is still listed, the file is still there)");

        await cell.GetByTestId("trash-delete-forever").ScrollIntoViewIfNeededAsync();
        await Press(c, cell.GetByTestId("trash-delete-forever"));
        await WaitUntilAsync(() => DialogIsOpenAsync(c));
        await Press(c, c.Page.GetByTestId("confirm-ok"));

        c.Check(await TimelineCheck.WaitUntilCountAsync(cell, 0, timeoutSeconds: 15), "delete forever: after the question the item leaves the trash page");
        c.Check(await WaitUntilAsync(async () => !RowExists(c.Copy, item.Id), 15), "delete forever: its database row is gone");
        c.Check(!File.Exists(original), "delete forever: its original file is gone from the disk");
        c.Check(!File.Exists(ThumbPath(c.Copy, item.Id, "small")) && !File.Exists(ThumbPath(c.Copy, item.Id, "preview")), "delete forever: both its thumbnails are gone from the disk");
        var sumAfter = Scalar(c.Copy, "SELECT COALESCE(SUM(SizeBytes), 0) FROM Assets");
        c.Check(sumAfter == sumBefore - row.SizeBytes, $"delete forever: the storage sum went down by its size ({row.SizeBytes:N0} bytes: {sumBefore:N0} to {sumAfter:N0})");

        await ForgetStepAsync(c, item, originalBytes, hash);
    }

    // ---- 4b. The photo stays deleted, until "forget" (task 3.6) ----

    // The item was just deleted forever. The server must remember its fingerprint: check says "deleted", the same file
    // is refused (409), "forget" makes it missing again, the upload works and the photo is back in the grid.
    private static async Task ForgetStepAsync(Ctx c, Item item, byte[] originalBytes, string hash)
    {
        const string countFingerprint = "SELECT COUNT(*) FROM DeletedFingerprints WHERE Sha256 = $hash";
        c.Check(originalBytes.Length > 0, $"forget: the original of \"{item.Name}\" was read before it was deleted ({originalBytes.Length:N0} bytes)");
        c.Check(Scalar(c.Copy, countFingerprint, ("$hash", hash)) == 1, "forget: the server saved the fingerprint of the deleted photo (one row)");
        c.Check(Scalar(c.Copy, "SELECT COUNT(*) FROM pragma_table_info('DeletedFingerprints')") == 3,
            "forget: the fingerprint table has only 3 columns (user, fingerprint, date): no file name, no size");

        var report = await c.AdminApi.GetLibraryReportAsync(c.Token);
        var inTable = Scalar(c.Copy, "SELECT COUNT(*) FROM DeletedFingerprints");
        c.Check(report.DeletedFingerprints == inTable && report.PerUser.Sum(u => u.DeletedFingerprints) == inTable && inTable >= 3,
            $"forget: the library report counts the fingerprints ({report.DeletedFingerprints}; per user: {string.Join(", ", report.PerUser.Where(u => u.DeletedFingerprints > 0).Select(u => $"{u.UserName} {u.DeletedFingerprints}"))})");

        var answer = await c.Api.CheckAssetsAsync([hash], c.Token);
        c.Check(answer.Missing.Count == 0 && answer.DeletedOnServer.SequenceEqual([hash]), "forget: assets/check says \"deleted on the server\" for it, not \"missing\"");

        var refused = await TusUpload.StartOnlyAsync(c.Http, originalBytes, item.Name, DateTime.UtcNow, c.Token);
        c.Check(refused == System.Net.HttpStatusCode.Conflict, $"forget: uploading the same file again is refused with 409 (got {(int)refused})");
        c.Check(Scalar(c.Copy, "SELECT COUNT(*) FROM Assets WHERE Sha256 = $hash", ("$hash", hash)) == 0, "forget: still no row for it after the refused upload");

        var forgotten = await c.Api.ForgetDeletedAsync([hash, hash.ToUpperInvariant()], c.Token); // twice in one call: counted once
        c.Check(forgotten == 1 && Scalar(c.Copy, countFingerprint, ("$hash", hash)) == 0, $"forget: \"forget\" removed the fingerprint (answer {forgotten})");
        c.Check(await c.Api.ForgetDeletedAsync([hash], c.Token) == 0, "forget: asking again is not an error (0 removed)");
        answer = await c.Api.CheckAssetsAsync([hash], c.Token);
        c.Check(answer.Missing.SequenceEqual([hash]) && answer.DeletedOnServer.Count == 0, "forget: assets/check says \"missing\" again, so the next backup uploads it");

        var file = Path.Combine(c.Copy.Folder, "forget-" + Path.GetFileName(item.Name));
        try
        {
            await File.WriteAllBytesAsync(file, originalBytes, c.Token);
            await TusUpload.UploadAsync(c.Http, file, DateTime.UtcNow, c.Token);
        }
        finally
        {
            File.Delete(file);
        }

        c.Check(Scalar(c.Copy, "SELECT COUNT(*) FROM Assets WHERE Sha256 = $hash AND DeletedAtUtc IS NULL", ("$hash", hash)) == 1, "forget: the upload works and the photo is a normal item again");
        var newId = Guid.Parse(ReadText(c.Copy, "SELECT Id FROM Assets WHERE Sha256 = $hash", ("$hash", hash))).ToString("D");
        var month = ReadText(c.Copy, "SELECT strftime('%Y-%m', TakenAtLocal) FROM Assets WHERE Sha256 = $hash", ("$hash", hash));
        var saved = ReadRow(c.Copy, newId);
        c.Check(File.Exists(OriginalPath(c.Copy, saved)) && new FileInfo(OriginalPath(c.Copy, saved)).Length == originalBytes.Length && Scalar(c.Copy, countFingerprint, ("$hash", hash)) == 0,
            "forget: its original is on the disk again with the same size, and no fingerprint came back");

        await Press(c, c.Page.GetByTestId("nav-photos"));
        await c.Page.WaitForURLAsync(url => !url.EndsWith("/trash", StringComparison.Ordinal), new PageWaitForURLOptions { Timeout = 15_000 });
        await c.Page.Locator("[data-testid=timeline] [data-testid=month]").First.WaitForAsync(new LocatorWaitForOptions { Timeout = 20_000 });
        await c.Page.Locator($"[data-month='{month}']").ScrollIntoViewIfNeededAsync();
        c.Check(await TimelineCheck.WaitUntilCountAsync(c.Page.Locator($"[data-testid=timeline] [data-asset='{newId}']"), 1, timeoutSeconds: 20),
            "forget: the photo is in the grid again, in its month");
        await c.Run.ScreenshotAsync(c.Page, $"4b-back-in-grid-{c.Size.Name}.png");

        await Press(c, c.Page.GetByTestId("nav-trash"));
        await c.Page.WaitForURLAsync(url => url.EndsWith("/trash", StringComparison.Ordinal), new PageWaitForURLOptions { Timeout = 15_000 });
        await c.Page.GetByTestId("trash-count").WaitForAsync(new LocatorWaitForOptions { Timeout = 20_000 });
    }

    // ---- 5. Empty trash ----

    private static async Task EmptyTrashStepAsync(Ctx c)
    {
        var rows = ReadTrashRows(c.Copy);
        var count = rows.Count;
        c.Check(count > 0 && await Text(c, "trash-count") == $"{count} items", $"empty trash: the page says \"{count} items\" and the database agrees");

        var listedBefore = await TrashIdsAsync(c); // the page may show fewer than the count: "Show more" holds the rest
        await Press(c, c.Page.GetByTestId("trash-empty"));
        c.Check(await WaitUntilAsync(() => DialogIsOpenAsync(c)) && await Text(c, "confirm-title") == "Empty the trash?", "empty trash: the question \"Empty the trash?\" appears");
        var message = await Text(c, "confirm-message");
        c.Check(message == $"{count} items will be deleted forever. They will not be backed up again from your phone. This cannot be undone.", $"empty trash: the question names the number (\"{message}\")");
        await c.Run.ScreenshotAsync(c.Page, $"5-empty-question-{c.Size.Name}.png");

        await Press(c, c.Page.GetByTestId("confirm-cancel"));
        c.Check(await WaitUntilAsync(async () => !await DialogIsOpenAsync(c)) && (await TrashIdsAsync(c)).SequenceEqual(listedBefore) && Scalar(c.Copy, "SELECT COUNT(*) FROM Assets WHERE DeletedAtUtc IS NOT NULL AND PurgeRequestedAtUtc IS NULL") == count, "empty trash: Cancel changes nothing (the same items are listed, none is marked in the database)");

        await Press(c, c.Page.GetByTestId("trash-empty"));
        await WaitUntilAsync(() => DialogIsOpenAsync(c));
        await Press(c, c.Page.GetByTestId("confirm-ok"));

        c.Check(await TimelineCheck.WaitUntilCountAsync(c.Page.GetByTestId("trash-is-empty"), 1, timeoutSeconds: 20)
            && await Text(c, "trash-is-empty") == "The trash is empty.", "empty trash: the page says \"The trash is empty.\"");
        c.Check(await c.Page.GetByTestId("trash-empty").IsDisabledAsync(), "empty trash: the Empty trash button is disabled now");

        // The server finishes the files in the background (it answered 202): give it a moment.
        var finished = await WaitUntilAsync(async () => rows.All(row => !RowExists(c.Copy, row.Id)), 30);
        c.Check(finished, $"empty trash: all {count} database rows are gone");
        c.Check(rows.All(row => !File.Exists(OriginalPath(c.Copy, row))), "empty trash: all their original files are gone from the disk");
        c.Check(rows.All(row => !File.Exists(ThumbPath(c.Copy, row.Id, "small")) && !File.Exists(ThumbPath(c.Copy, row.Id, "preview"))), "empty trash: all their thumbnails are gone from the disk");
        c.Check((await c.Api.GetTrashAsync(c.Token)).TotalCount == 0, "empty trash: the server's trash is empty");
        await c.Run.ScreenshotAsync(c.Page, $"5-empty-{c.Size.Name}.png");

        await c.Page.ReloadAsync();
        c.Check(await TimelineCheck.WaitUntilCountAsync(c.Page.GetByTestId("trash-is-empty"), 1, timeoutSeconds: 20), "empty trash: after a reload the trash is still empty");

        await Press(c, c.Page.GetByTestId("nav-photos"));
        await c.Page.Locator("[data-testid=timeline] [data-testid=month]").First.WaitForAsync(new LocatorWaitForOptions { Timeout = 20_000 });
        c.Check(await WaitGridMatchesAsync(c), "empty trash: the photo grid still matches the server (months and counts)");
    }

    // ----- Talking to the page -----

    private static Task Press(Ctx c, ILocator locator) => c.Phone ? locator.TapAsync() : locator.ClickAsync();

    private static async Task LoadGridAsync(Ctx c)
    {
        await c.Page.GotoAsync(c.Url("/"));
        await c.Page.Locator("[data-testid=timeline] [data-asset]").First.WaitForAsync(new LocatorWaitForOptions { Timeout = 30_000 });
        await TimelineCheck.WaitUntilAsync(c.Page, TimelineCheck.VisibleImagesAllLoadedScript, timeoutSeconds: 30);
    }

    // Every item in the order of the grid: months newest first, inside a month newest first (the server's truth).
    private static async Task<List<Item>> LoadOrderAsync(Ctx c)
    {
        var order = new List<Item>();
        foreach (var bucket in await c.Api.GetBucketsAsync(c.Token))
        {
            order.AddRange((await c.Api.GetMonthAsync(bucket.Month, c.Token)).Select(asset => new Item(bucket.Month, asset)));
        }

        return order;
    }

    // Scrolls to the item's month, opens the item with a click or a tap, and waits until the viewer shows it and has the focus.
    private static async Task OpenCellAsync(Ctx c, Item item)
    {
        await c.Page.Locator($"[data-month='{item.Month}']").ScrollIntoViewIfNeededAsync();
        var cell = c.Page.Locator($"[data-testid=timeline] [data-asset='{item.Id}']");
        await TimelineCheck.WaitUntilCountAsync(cell, 1, timeoutSeconds: 30);
        await cell.EvaluateAsync("e => e.scrollIntoView({ block: 'center' })");
        await c.Page.WaitForTimeoutAsync(300);
        await Press(c, cell);
        await c.Page.GetByTestId("viewer").WaitForAsync(new LocatorWaitForOptions { Timeout = 15_000 });
        await TimelineCheck.WaitUntilAsync(c.Page,
            "() => { const v = document.querySelector('[data-testid=viewer]'); return !!v && v.contains(document.activeElement); }", timeoutSeconds: 10);
        await WaitUntilAsync(async () => await ShownIdAsync(c) == item.Id);
    }

    private static async Task CloseViewerAsync(Ctx c)
    {
        if (await ViewerIsOpenAsync(c))
        {
            await Press(c, c.Page.GetByTestId("viewer-close"));
        }

        await WaitUntilAsync(async () => !await ViewerIsOpenAsync(c));
        await c.Page.WaitForTimeoutAsync(300);
    }

    // The Delete key (desktop) or the Delete button, then waits for the question.
    private static async Task AskDeleteAsync(Ctx c, bool useKey)
    {
        if (useKey)
        {
            await c.Page.Keyboard.PressAsync("Delete");
        }
        else
        {
            await Press(c, c.Page.GetByTestId("viewer-delete"));
        }

        await WaitUntilAsync(() => DialogIsOpenAsync(c), 10);
    }

    // Esc on a computer; on a phone a tap in the dark beside the question.
    private static async Task DismissDialogAsync(Ctx c)
    {
        if (c.Phone)
        {
            await c.Page.Touchscreen.TapAsync(6, 6);
        }
        else
        {
            await c.Page.Keyboard.PressAsync("Escape");
        }
    }

    private static async Task<bool> DialogIsOpenAsync(Ctx c) => await c.Page.Locator("dialog[open][data-testid=confirm-dialog]").CountAsync() == 1;

    private static Task<bool> FocusIsOnCancelAsync(Ctx c) =>
        c.Page.EvaluateAsync<bool>("() => document.activeElement?.getAttribute('data-testid') === 'confirm-cancel'");

    private sealed record Colour(int R, int G, int B)
    {
        public override string ToString() => $"{R}, {G}, {B}";
    }

    private static async Task<Colour?> ConfirmButtonColourAsync(Ctx c)
    {
        var text = await c.Page.EvaluateAsync<string?>("() => { const b = document.querySelector('dialog[open] [data-testid=confirm-ok]'); return b ? getComputedStyle(b).backgroundColor : null; }");
        var match = text is null ? null : Regex.Match(text, @"rgba?\((\d+),\s*(\d+),\s*(\d+)");
        return match is { Success: true }
            ? new Colour(int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture), int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture))
            : null;
    }

    private static async Task<bool> ViewerIsOpenAsync(Ctx c) => await c.Page.GetByTestId("viewer").CountAsync() > 0;

    private static async Task<string?> ShownIdAsync(Ctx c)
    {
        var stage = c.Page.GetByTestId("viewer-stage");
        return await stage.CountAsync() == 0 ? null : await stage.GetAttributeAsync("data-asset");
    }

    private static async Task<string> Text(Ctx c, string testId)
    {
        var locator = c.Page.GetByTestId(testId);
        return await locator.CountAsync() == 0 ? "" : ((await locator.First.TextContentAsync()) ?? "").Trim();
    }

    private static async Task<string> ClassOfAsync(Ctx c, string testId) => await c.Page.GetByTestId(testId).GetAttributeAsync("class") ?? "";

    private static async Task<int> MonthCountAsync(Ctx c, string month)
    {
        var text = await c.Page.Locator($"[data-testid=timeline] [data-month='{month}'] [data-testid=month-count]").AllTextContentsAsync();
        return text.Count == 0 ? 0 : int.Parse(Regex.Match(text[0], @"\d+").Value, CultureInfo.InvariantCulture);
    }

    private static async Task<List<string>> TrashIdsAsync(Ctx c) =>
        (await c.Page.EvaluateAsync<string[]>("() => [...document.querySelectorAll('[data-testid=trash-item]')].map(i => i.dataset.asset)")).ToList();

    private static Task<bool> HasNoSidewaysScrollAsync(Ctx c) =>
        c.Page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= window.innerWidth");

    // The thumbnails are loaded lazily: bring each one on the screen once, then wait until all of them have a picture.
    private static async Task<bool> ScrollThumbnailsIntoViewAndWaitAsync(Ctx c)
    {
        await c.Page.EvaluateAsync(
            "async () => { for (const i of document.querySelectorAll('[data-testid=trash-cell] img')) { i.scrollIntoView({ block: 'center' }); await new Promise(r => setTimeout(r, 150)); } window.scrollTo(0, 0); }");
        return await TimelineCheck.WaitUntilAsync(c.Page,
            "() => { const imgs = [...document.querySelectorAll('[data-testid=trash-cell] img')]; return imgs.every(i => i.complete && i.naturalWidth > 0); }", timeoutSeconds: 30);
    }

    // The grid (the page of the photos) shows the same months and counts as the server, and, for the given months that
    // are on the page, the same cells in the same order (a month that is only partly loaded must match the start of the
    // server's list). Waits a few seconds, because the page changes a moment after a click.
    private static async Task<bool> WaitGridMatchesAsync(Ctx c, params string[] months)
    {
        var problem = "";
        var end = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < end)
        {
            problem = await GridProblemAsync(c, months);
            if (problem.Length == 0)
            {
                return true;
            }

            await Task.Delay(300);
        }

        c.Run.Note($"[{c.Size.Name}] the grid does not match the server: {problem}");
        return false;
    }

    private static async Task<string> GridProblemAsync(Ctx c, string[] months)
    {
        var buckets = await c.Api.GetBucketsAsync(c.Token);
        var expectedHeaders = buckets.Select(b => $"{b.Month}={(b.Count == 1 ? "1 item" : b.Count.ToString(CultureInfo.InvariantCulture) + " items")}").ToList();
        var headers = (await c.Page.EvaluateAsync<string[]>(
            "() => [...document.querySelectorAll('[data-testid=timeline] [data-testid=month]')].map(s => s.dataset.month + '=' + s.querySelector('[data-testid=month-count]').textContent.trim())")).ToList();
        if (!headers.SequenceEqual(expectedHeaders))
        {
            return $"months on the page [{string.Join(", ", headers)}], on the server [{string.Join(", ", expectedHeaders)}]";
        }

        foreach (var month in months.Distinct().Where(m => buckets.Any(b => b.Month == m)))
        {
            var expected = (await c.Api.GetMonthAsync(month, c.Token)).Select(a => a.Id.ToString("D")).ToList();
            var ids = (await c.Page.EvaluateAsync<string[]>(
                "(m) => [...document.querySelectorAll(`[data-testid=timeline] [data-month='${m}'] [data-testid=month-cells] [data-asset]`)].map(c => c.dataset.asset)", month)).ToList();
            // A month taller than the screen is loaded page by page, only as far as it is near the window (see check 2.4).
            // So the cells on the page must be exactly the FIRST ones of the server's list: same order, no gap, nothing deleted.
            if (ids.Count == 0 || !ids.SequenceEqual(expected.Take(ids.Count)))
            {
                return $"{month}: the {ids.Count} cells on the page are not the first {ids.Count} of the {expected.Count} on the server (or a different order)";
            }
        }

        return "";
    }

    private static async Task<bool> WaitUntilAsync(Func<Task<bool>> condition, int seconds = 5)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end)
        {
            if (await condition())
            {
                return true;
            }

            await Task.Delay(100);
        }

        return await condition();
    }

    // ----- The copy's files and database -----

    private static string OriginalPath(StorageCopy copy, DbRow row) => Path.GetFullPath(Path.Combine(copy.StorageRoot, row.RelativePath));

    // thumbs/<first 2 characters of the id>/<id>-small.webp (ThumbnailPaths in Core builds the same name).
    private static string ThumbPath(StorageCopy copy, string id, string size) =>
        Path.Combine(copy.StorageRoot, "thumbs", id[..2], $"{id}-{size}.webp");

    private static SqliteConnection Open(StorageCopy copy, bool write) =>
        new(new SqliteConnectionStringBuilder
        {
            DataSource = copy.DatabaseFile,
            Mode = write ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadOnly,
            Pooling = false, // let go of the file when closed: the copy is deleted later
        }.ToString());

    private static long Scalar(StorageCopy copy, string sql, params (string Name, object Value)[] parameters)
    {
        using var connection = Open(copy, write: false);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return Convert.ToInt64(command.ExecuteScalar() ?? 0L, CultureInfo.InvariantCulture);
    }

    private static string ReadText(StorageCopy copy, string sql, params (string Name, object Value)[] parameters)
    {
        using var connection = Open(copy, write: false);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return Convert.ToString(command.ExecuteScalar(), CultureInfo.InvariantCulture) ?? "";
    }

    private static void Execute(StorageCopy copy, string sql, params (string Name, object Value)[] parameters)
    {
        using var connection = Open(copy, write: true);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        command.ExecuteNonQuery();
    }

    private static bool RowExists(StorageCopy copy, string id) =>
        Scalar(copy, "SELECT COUNT(*) FROM Assets WHERE lower(Id) = $id", ("$id", id)) > 0;

    private static DbRow ReadRow(StorageCopy copy, string id)
    {
        using var connection = Open(copy, write: false);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT RelativePath, SizeBytes FROM Assets WHERE lower(Id) = $id";
        command.Parameters.AddWithValue("$id", id);
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new DbRow(id, reader.GetString(0), reader.GetInt64(1))
            : throw new VisualCheckException($"The copy's database has no row for {id}.");
    }

    // Every row that is in the trash and not yet marked "delete forever".
    private static List<DbRow> ReadTrashRows(StorageCopy copy)
    {
        var rows = new List<DbRow>();
        using var connection = Open(copy, write: false);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id, RelativePath, SizeBytes FROM Assets WHERE DeletedAtUtc IS NOT NULL AND PurgeRequestedAtUtc IS NULL";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new DbRow(Guid.Parse(reader.GetString(0)).ToString("D"), reader.GetString(1), reader.GetInt64(2)));
        }

        return rows;
    }

    // The way EF Core writes a date in SQLite, so the server reads it back as a normal date.
    private static string SqlDate(DateTime utc) => utc.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture);
}
