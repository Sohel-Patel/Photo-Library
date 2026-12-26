using System.Globalization;
using Microsoft.Playwright;
using PhotoLibrary.Contracts.Assets;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 2.7: video posters, on ONE temporary copy of <c>.devdata</c> (<see cref="StorageCopy"/>, prefix <c>2.7-</c>) with its own
/// servers (<see cref="CopyServer"/>). The dev server (port of <c>--server</c>) is only needed for the dev login; the dev
/// library's files are listed before and after and must be the same. FFmpeg must be on the PATH (the check makes its own
/// test clips with it and measures the videos with ffprobe).
/// <list type="number">
/// <item>0. Before any server: every video of the copy is set to Pending (no error, no size) and its poster files are deleted.</item>
/// <item>Part A, no FFmpeg (<c>--FfmpegPath</c> names an empty folder): the log says so and names the path; nothing is tried
///   (no "Thumbnails:" line, no error); the report shows every video Pending; the grid shows grey cells. Three made-up clips are
///   uploaded (0.5 s, 3 s portrait with the turn flag, a broken one cut in half): they stay Pending. One video goes to the trash.
///   The server stops, the copy stays.</item>
/// <item>Part B, no setting (FFmpeg next to the server program, else from the PATH), same copy: the log says "FFmpeg found". Every video outside the trash becomes Ready,
///   the broken clip Failed with a reason, the trashed one stays Pending. Every poster: both links 200 WebP, small enough,
///   upright (the shape of <c>ffprobe</c>'s size plus rotation). Desktop (1280 x 800) and phone (390 x 844, touch): the grid
///   (picture + badge, grey cells for failed videos), the viewer (the poster before Play, plays, a swipe on the phone), the
///   Trash page (a poster cell and a grey cell), Restore (the Pending video gets its poster after Restore).</item>
/// <item>End: servers stopped, ports free, copy deleted, <c>.devdata</c> unchanged.</item>
/// </list>
/// </summary>
public sealed class VideoPosterCheck : IVisualCheck
{
    public string Name => "2.7";

    public string Description =>
        "Video posters on a temp copy of .devdata: without FFmpeg (grey cells, nothing tried), then with FFmpeg (posters upright, a broken clip fails, trash + restore), grid, viewer, Trash page, desktop and phone";

    private const string ModifiedDateNote = "the clips say they were modified 20 days ago";

    private sealed record Size(string Name, int Width, int Height, bool IsMobile);

    /// <summary>A made-up clip. <see cref="Upright"/> is the size people see (null for the broken clip).</summary>
    private sealed record Clip(string FileName, double Seconds, int Width, int Height, bool TurnedBy90, bool Broken)
    {
        public (int Width, int Height)? Upright => Broken ? null : TurnedBy90 ? (Height, Width) : (Width, Height);
    }

    private static readonly Clip HalfSecond = new("half-second.mp4", 0.5, 320, 240, false, false);
    private static readonly Clip Portrait = new("portrait-3s.mp4", 3, 640, 360, true, false);
    private static readonly Clip Broken = new("broken-cut-in-half.mp4", 3, 320, 240, false, true);
    private static readonly Clip[] Clips = [HalfSecond, Portrait, Broken];

    /// <summary>A video row of the copy's database.</summary>
    private sealed record VideoRow(string Id, string RelativePath, string FileName, bool InTrash);

    private sealed record Item(string Month, AssetSummary Asset)
    {
        public string Id => Asset.Id.ToString("D");

        public bool IsVideo => Asset.Type == "Video";

        public string Name => Asset.OriginalFileName;
    }

    // What the whole run shares.
    private sealed class Ctx(CheckRun run, FfmpegTools tools, StorageCopy copy, CancellationToken token)
    {
        public CheckRun Run => run;

        public FfmpegTools Tools => tools;

        public StorageCopy Copy => copy;

        public CancellationToken Token => token;

        public CopyServer Server { get; set; } = null!;

        public DevApi Api { get; set; } = null!;

        /// <summary>The dev admin's login, only for <c>admin/...</c> calls (the library report).</summary>
        public DevApi AdminApi { get; set; } = null!;

        /// <summary>Every video the copy had before the check changed anything.</summary>
        public List<VideoRow> Originals { get; } = [];

        /// <summary>The video that goes to the trash while it is still Pending (Part A) and is restored in Part B.</summary>
        public VideoRow? TrashedPending { get; set; }

        public string ClipsFolder => Path.Combine(copy.Folder, "clips");

        public string NoFfmpegFolder => Path.Combine(copy.Folder, "no-ffmpeg-here");

        public void Check(bool ok, string step) => run.Check(ok, step);
    }

    // One browser window (desktop or phone) on the copy server.
    private sealed class View(Ctx c, IPage page, Size size, ICDPSession? cdp)
    {
        public Ctx C => c;

        public IPage Page => page;

        public Size Size => size;

        public ICDPSession? Cdp => cdp;

        public bool Phone => size.IsMobile;

        public void Check(bool ok, string step) => c.Run.Check(ok, $"[{size.Name}] {step}");

        public Task ShotAsync(string name, bool fullPage = false) => c.Run.ScreenshotAsync(page, $"{name}-{size.Name}.png", fullPage);
    }

    public async Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken)
    {
        var tools = FfmpegTools.FindOnPath()
            ?? throw new VisualCheckException("Check 2.7 needs ffmpeg and ffprobe on the PATH (it makes test clips and measures videos with them). Install FFmpeg, then run it again.");

        var repoRoot = TempServer.FindRepoRoot(AppContext.BaseDirectory);
        var devLibrary = Path.Combine(repoRoot, ".devdata");
        var libraryBefore = TimelineCheck.DescribeFiles(Path.Combine(devLibrary, "library"));
        var thumbsBefore = TimelineCheck.DescribeFiles(Path.Combine(devLibrary, "thumbs"));

        var leftovers = StorageCopy.DeleteLeftovers(StorageCopy.DefaultParent);
        if (leftovers > 0)
        {
            run.Note($"deleted {leftovers} leftover temp folder(s) of an earlier run that crashed");
        }

        var copy = await StorageCopy.CreateAsync(devLibrary, StorageCopy.DefaultParent, StorageCopy.PrefixOfCheck27, cancellationToken);
        run.Note($"copied the dev library ({copy.Files} files, {copy.Bytes / 1024.0 / 1024.0:0.0} MB) to {copy.Folder}");
        run.Note($"FFmpeg for the clips and for ffprobe: {tools.Ffmpeg}");

        var c = new Ctx(run, tools, copy, cancellationToken);
        CopyServer? server = null;
        try
        {
            if (!PrepareCopy(c))
            {
                return;
            }

            // ---- Part A: no FFmpeg ----
            server = await CopyServer.StartAsync(repoRoot, copy, ["--FfmpegPath", c.NoFfmpegFolder], cancellationToken);
            c.Server = server;
            run.Note($"[A] the copy server runs at {server.Address}, FfmpegPath = {c.NoFfmpegFolder} (an empty folder)");
            await PartAAsync(c);

            await server.StopKeepingCopyAsync();
            run.Check(server.ProcessGone, "[A] the first server stopped (its process tree is gone)");
            run.Check(server.PortFree, $"[A] port {server.Address.Port} is free again, and the copy is still there");
            run.Check(File.Exists(copy.DatabaseFile), "[A] the copy's database was kept for the second server");
            server = null;

            // ---- Part B: FFmpeg from the PATH, same copy ----
            server = await CopyServer.StartAsync(repoRoot, copy, [], cancellationToken);
            c.Server = server;
            run.Note($"[B] the copy server runs at {server.Address}, FfmpegPath is empty (the server finds FFmpeg by itself; its log names the file)");
            await PartBAsync(c);
        }
        catch (VisualCheckException ex)
        {
            run.Check(false, ex.Message);
        }
        finally
        {
            if (server is null)
            {
                run.Check(copy.Delete(), "the temp folder (copy of .devdata) is deleted");
            }
            else
            {
                await server.DisposeAsync();
                run.Check(server.ProcessGone, "the copy server stopped (its process tree is gone)");
                run.Check(server.PortFree, $"port {server.Address.Port} is free again");
                run.Check(server.FolderDeleted && !Directory.Exists(copy.Folder), "the temp folder (copy of .devdata) is deleted");
            }
        }

        run.CheckBrowserErrors();
        run.Check(StorageCopy.FindLeftovers(StorageCopy.DefaultParent).Count == 0, "no temp copy of .devdata is left behind");
        run.Check(TimelineCheck.DescribeFiles(Path.Combine(devLibrary, "library")) == libraryBefore,
            ".devdata is untouched: the list of files (name, size, date) in .devdata/library is the same as before");
        run.Check(TimelineCheck.DescribeFiles(Path.Combine(devLibrary, "thumbs")) == thumbsBefore,
            ".devdata is untouched: the list of files (name, size, date) in .devdata/thumbs is the same as before");
    }

    // ---- Step 0: before any server, every video is "not made yet" ----

    private static bool PrepareCopy(Ctx c)
    {
        c.Originals.AddRange(CopyDatabase.Query(c.Copy,
            "SELECT Id, RelativePath, OriginalFileName, DeletedAtUtc IS NOT NULL FROM Assets WHERE Type = 'Video'",
            r => new VideoRow(Guid.Parse(r.GetString(0)).ToString("D"), r.GetString(1), r.GetString(2), r.GetInt64(3) != 0)));
        if (c.Originals.Count < 3 || c.Originals.Count(v => !v.InTrash) < 3)
        {
            c.Check(false, "the dev library has at least 3 videos outside the trash (upload some first)");
            return false;
        }

        var deleted = 0;
        foreach (var video in c.Originals)
        {
            foreach (var size in new[] { "small", "preview" })
            {
                var file = ThumbPath(c.Copy, video.Id, size);
                if (File.Exists(file))
                {
                    File.Delete(file);
                    deleted++;
                }
            }
        }

        // Pending, no reason, no size: so that Part B shows the job fills them in.
        var changed = CopyDatabase.Execute(c.Copy, "UPDATE Assets SET ThumbStatus = 'Pending', ThumbError = NULL, Width = NULL, Height = NULL WHERE Type = 'Video'");
        c.Run.Note($"step 0, before any server: {changed} video(s) set to Pending (no error, no size), {deleted} poster file(s) deleted from the copy");
        c.Check(CopyDatabase.Scalar(c.Copy, "SELECT COUNT(*) FROM Assets WHERE Type = 'Video' AND ThumbStatus <> 'Pending'") == 0, "step 0: every video of the copy is Pending now");
        return true;
    }

    // ---- Part A: without FFmpeg ----

    private static async Task PartAAsync(Ctx c)
    {
        var line = await WaitForLogLineAsync(c.Server, "FFmpeg not found");
        c.Run.Note($"[A] log: {line?.Trim() ?? "(no such line)"}");
        c.Check(line is not null && line.Contains(c.NoFfmpegFolder, StringComparison.Ordinal) && line.Contains("Video posters are skipped", StringComparison.Ordinal),
            "A: the log says FFmpeg was not found, names the wrong path from the setting, and says posters are skipped");
        c.Check(!c.Server.ReadLog().Any(l => l.Contains("FFmpeg found", StringComparison.Ordinal)), "A: the log does not say FFmpeg was found (the PATH is not tried when the setting is wrong)");

        using var http = new HttpClient { BaseAddress = c.Server.Address };
        c.Api = await DevApi.LoginAsync(http, c.Run.Credentials, c.Token);
        c.AdminApi = await DevApi.LoginAsAdminAsync(c.Server.Address, c.Run.Credentials, c.Token);

        await Task.Delay(3000); // if the job wanted to do something with the videos, it would have by now
        var report = await c.AdminApi.GetLibraryReportAsync(c.Token);
        c.Check(report.Videos == c.Originals.Count && report.VideosPending == c.Originals.Count && report.VideosReady == 0 && report.VideosFailed == 0,
            $"A: the report shows every video Pending ({report.VideosPending} of {report.Videos}; ready {report.VideosReady}, failed {report.VideosFailed})");

        // The grid: grey cells only.
        var page = await c.Run.NewPageAsync(1280, 800, isMobile: false);
        var view = new View(c, page, new Size("desktop", 1280, 800, false), null);
        await PageLogin.LoginAsync(c.Run, page, c.Server.Address);
        var order = await LoadOrderAsync(c.Api, c.Token);
        var videoMonth = BusiestVideoMonth(order);
        await page.Locator("[data-testid=timeline] [data-testid=month]").First.WaitForAsync(new LocatorWaitForOptions { Timeout = 30_000 });
        await CheckMonthCellsAsync(view, order, videoMonth, "A: ");
        await view.ShotAsync("A-grid-grey");

        // Three made-up clips over tus: they stay Pending too.
        var modified = DateTime.UtcNow.AddDays(-20);
        foreach (var clip in Clips)
        {
            var file = Path.Combine(c.ClipsFolder, clip.FileName);
            await c.Tools.MakeClipAsync(file, clip.Seconds, clip.Width, clip.Height, clip.TurnedBy90, c.Token);
            if (clip.Broken)
            {
                await FfmpegTools.CutInHalfAsync(file, c.Token);
            }

            await TusUpload.UploadAsync(http, file, modified, c.Token);
        }

        c.Run.Note($"A: uploaded {Clips.Length} made-up clips over tus ({ModifiedDateNote})");
        await Task.Delay(3000);
        report = await c.AdminApi.GetLibraryReportAsync(c.Token);
        c.Check(report.Videos == c.Originals.Count + Clips.Length && report.VideosPending == report.Videos && report.VideosReady == 0,
            $"A: after the upload there are {report.Videos} videos, all of them still Pending ({report.VideosPending})");
        order = await LoadOrderAsync(c.Api, c.Token);
        c.Check(Clips.All(clip => order.Any(i => i.Name == clip.FileName && i.Asset.ThumbStatus == "Pending")), "A: the 3 clips are in the library and Pending");

        // One Pending video goes to the trash: it must stay Pending in Part B until it is restored.
        c.TrashedPending = c.Originals.Where(v => !v.InTrash).OrderBy(v => v.RelativePath, StringComparer.Ordinal).Last();
        await c.Api.MoveToTrashAsync(Guid.Parse(c.TrashedPending.Id), c.Token);
        c.Check(CopyDatabase.Scalar(c.Copy, "SELECT COUNT(*) FROM Assets WHERE lower(Id) = $id AND DeletedAtUtc IS NOT NULL", ("$id", c.TrashedPending.Id)) == 1,
            $"A: \"{c.TrashedPending.FileName}\" is in the trash (still Pending)");

        // No work was done, and nothing went wrong.
        var log = c.Server.ReadLog();
        c.Check(!log.Any(l => l.Contains("Thumbnails:", StringComparison.Ordinal)), "A: the log has no \"Thumbnails:\" line (the job did nothing)");
        c.Check(!log.Any(l => l.Contains(" ERR]", StringComparison.Ordinal)), "A: the log has no error line");
        var warnings = log.Where(l => l.Contains(" WRN]", StringComparison.Ordinal)).ToList();
        c.Run.Note($"A: {warnings.Count} warning line(s) in the log{(warnings.Count == 0 ? "" : ": " + string.Join(" | ", warnings.Select(w => w.Trim())))}");
        c.Check(CopyDatabase.Scalar(c.Copy, "SELECT COUNT(*) FROM Assets WHERE Type = 'Video' AND ThumbStatus <> 'Pending'") == 0, "A: in the database every video is still Pending");
    }

    // ---- Part B: with FFmpeg ----

    private static async Task PartBAsync(Ctx c)
    {
        var line = await WaitForLogLineAsync(c.Server, "FFmpeg found");
        c.Run.Note($"[B] log: {line?.Trim() ?? "(no such line)"}");
        c.Check(line is not null && line.Contains("ffmpeg version", StringComparison.Ordinal), "B: the log says FFmpeg was found, with its version");

        var started = DateTime.UtcNow;
        var done = await PollAsync(() => CopyDatabase.Scalar(c.Copy, "SELECT COUNT(*) FROM Assets WHERE Type = 'Video' AND ThumbStatus = 'Pending' AND DeletedAtUtc IS NULL") == 0, 120);
        c.Check(done, $"B: no video outside the trash is Pending any more ({(DateTime.UtcNow - started).TotalSeconds:0} s after the start)");
        var batches = c.Server.ReadLog().Where(l => l.Contains("Thumbnails:", StringComparison.Ordinal)).Select(l => l.Trim()).ToList();
        c.Run.Note($"B: log: {string.Join(" | ", batches)}");

        using var http = new HttpClient { BaseAddress = c.Server.Address };
        c.Api = await DevApi.LoginAsync(http, c.Run.Credentials, c.Token);
        c.AdminApi = await DevApi.LoginAsAdminAsync(c.Server.Address, c.Run.Credentials, c.Token);
        var order = await LoadOrderAsync(c.Api, c.Token);
        var videos = order.Where(i => i.IsVideo).ToList();
        var report = await c.AdminApi.GetLibraryReportAsync(c.Token);

        // The result in numbers.
        var total = c.Originals.Count + Clips.Length;
        c.Check(report.Videos == total && report.VideosReady == total - 2 && report.VideosFailed == 1 && report.VideosPending == 1,
            $"B: the report shows {total} videos: {report.VideosReady} Ready, {report.VideosFailed} Failed, {report.VideosPending} Pending (expected {total - 2}, 1 and 1: the trashed one)");
        // The admin's report has only numbers now (task 4.6d); the reason is read from the copy's own database.
        var reason = CopyDatabase.Text(c.Copy, "SELECT ThumbError FROM Assets WHERE OriginalFileName = $name AND ThumbStatus = 'Failed'", ("$name", Broken.FileName));
        c.Check(report.PerUser.Sum(u => u.ThumbnailsFailed) == 1 && !string.IsNullOrWhiteSpace(reason),
            $"B: only the broken clip failed (the report counts 1), and its reason is saved (\"{reason}\")");
        c.Check(videos.Where(v => v.Name != Broken.FileName).All(v => v.Asset.ThumbStatus == "Ready"), "B: every other video (outside the trash), and both good clips, is Ready");
        c.Check(videos.Single(v => v.Name == Broken.FileName).Asset.ThumbStatus == "Failed", "B: the broken clip is Failed");

        var trashed = c.TrashedPending!;
        c.Check(CopyDatabase.Text(c.Copy, "SELECT ThumbStatus FROM Assets WHERE lower(Id) = $id", ("$id", trashed.Id)) == "Pending"
            && !File.Exists(ThumbPath(c.Copy, trashed.Id, "small")) && !File.Exists(ThumbPath(c.Copy, trashed.Id, "preview")),
            $"B: the trashed video \"{trashed.FileName}\" is still Pending and has no poster files");

        var ready = videos.Where(v => v.Asset.ThumbStatus == "Ready").ToList();
        c.Check(ready.All(v => File.Exists(ThumbPath(c.Copy, v.Id, "small")) && File.Exists(ThumbPath(c.Copy, v.Id, "preview"))), $"B: all {ready.Count} Ready videos have both WebP files on disk");

        // The two sizes.
        var desktop = new View(c, await c.Run.NewPageAsync(1280, 800, isMobile: false), new Size("desktop", 1280, 800, false), null);
        await PageLogin.LoginAsync(c.Run, desktop.Page, c.Server.Address);
        await PostersStepAsync(desktop, ready);
        await GridStepAsync(desktop, order);
        await ViewerStepAsync(desktop, order);
        await TrashStepAsync(desktop, order, withPending: true);

        var phonePage = await c.Run.NewPageAsync(390, 844, isMobile: true);
        var phone = new View(c, phonePage, new Size("phone", 390, 844, true), await phonePage.Context.NewCDPSessionAsync(phonePage));
        await PageLogin.LoginAsync(c.Run, phone.Page, c.Server.Address);
        order = await LoadOrderAsync(c.Api, c.Token);
        await GridStepAsync(phone, order);
        await ViewerStepAsync(phone, order);
        await TrashStepAsync(phone, order, withPending: false);

        // After the restores: nothing is Pending any more.
        report = await c.AdminApi.GetLibraryReportAsync(c.Token);
        c.Check(report.VideosPending == 0 && report.VideosFailed == 1 && report.VideosReady == total - 1,
            $"B: at the end {report.VideosReady} videos are Ready, {report.VideosFailed} Failed, {report.VideosPending} Pending (expected {total - 1}, 1, 0)");
        var log = c.Server.ReadLog();
        c.Check(!log.Any(l => l.Contains(" ERR]", StringComparison.Ordinal)), "B: the log has no error line");
        c.Run.Note($"B: warning line(s) in the log: {string.Join(" | ", log.Where(l => l.Contains(" WRN]", StringComparison.Ordinal)).Select(w => w.Trim()))}");
    }

    // ---- B1: every poster, in numbers ----

    private static async Task PostersStepAsync(View v, List<Item> ready)
    {
        var c = v.C;
        var relativePaths = CopyDatabase.Query(c.Copy, "SELECT Id, RelativePath FROM Assets WHERE Type = 'Video'",
            r => (Id: Guid.Parse(r.GetString(0)).ToString("D"), Path: r.GetString(1))).ToDictionary(r => r.Id, r => r.Path);

        var links = ready.SelectMany(i => new[] { i.Asset.Urls.Small!, i.Asset.Urls.Preview! }).ToList();
        var answers = await v.Page.EvaluateAsync<string[]>(
            @"async links => {
                const out = [];
                for (const link of links) {
                    try {
                        const r = await fetch(link);
                        if (!r.ok) { out.push(`${r.status}||0|0`); continue; }
                        const bitmap = await createImageBitmap(await r.blob());
                        out.push(`${r.status}|${r.headers.get('content-type')}|${bitmap.width}|${bitmap.height}`);
                    } catch (e) { out.push(`error||0|0`); }
                }
                return out;
            }", links);

        var problems = new List<string>();
        var shapes = new List<string>();
        for (var i = 0; i < ready.Count; i++)
        {
            var item = ready[i];
            var small = Parse(answers[i * 2]);
            var preview = Parse(answers[(i * 2) + 1]);
            var expected = await c.Tools.ReadUprightSizeAsync(Path.Combine(c.Copy.StorageRoot, relativePaths[item.Id]), c.Token);

            if (small.Status != 200 || preview.Status != 200 || small.Type != "image/webp" || preview.Type != "image/webp")
            {
                problems.Add($"{item.Name}: links answered {small.Status} {small.Type} / {preview.Status} {preview.Type}");
                continue;
            }

            if (Math.Max(small.Width, small.Height) > 400 || Math.Max(preview.Width, preview.Height) > 1920)
            {
                problems.Add($"{item.Name}: too big (small {small.Width}x{small.Height}, preview {preview.Width}x{preview.Height})");
            }

            if (!SameShape(small, expected) || !SameShape(preview, expected))
            {
                problems.Add($"{item.Name}: the shape is not upright {expected.Width}x{expected.Height} (small {small.Width}x{small.Height}, preview {preview.Width}x{preview.Height})");
            }

            if (item.Asset.Width != expected.Width || item.Asset.Height != expected.Height)
            {
                problems.Add($"{item.Name}: the server says {item.Asset.Width}x{item.Asset.Height}, ffprobe says upright {expected.Width}x{expected.Height}");
            }

            if (expected.Height > expected.Width)
            {
                shapes.Add($"{item.Name} {expected.Width}x{expected.Height} -> preview {preview.Width}x{preview.Height}");
            }
        }

        v.Check(problems.Count == 0, $"posters: all {ready.Count} Ready videos have a small and a preview link (200, WebP, at most 400 and 1920 px, upright like ffprobe says, width and height filled in)");
        foreach (var problem in problems.Take(10))
        {
            c.Run.Note($"problem: {problem}");
        }

        c.Run.Note($"portrait videos: {shapes.Count} ({string.Join("; ", shapes.Take(4))}{(shapes.Count > 4 ? "; ..." : "")})");
        var portraitClip = ready.Single(i => i.Name == Portrait.FileName);
        v.Check(portraitClip.Asset.Width == 360 && portraitClip.Asset.Height == 640, $"posters: the portrait clip (saved 640x360 + turn flag) is {portraitClip.Asset.Width}x{portraitClip.Asset.Height} on the server (upright 360x640)");
        v.Check(ready.Any(i => i.Name == HalfSecond.FileName), "posters: the 0.5 s clip has a poster (taken from the first picture: there is none at 1 s)");
    }

    private sealed record PosterAnswer(int Status, string Type, int Width, int Height);

    private static PosterAnswer Parse(string text)
    {
        var parts = text.Split('|');
        return new PosterAnswer(
            int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var status) ? status : 0,
            parts[1],
            int.Parse(parts[2], CultureInfo.InvariantCulture),
            int.Parse(parts[3], CultureInfo.InvariantCulture));
    }

    // The same shape (width : height) as the video, within 3 % (the pictures are scaled and rounded to whole pixels).
    private static bool SameShape(PosterAnswer poster, (int Width, int Height) expected)
    {
        if (poster.Width <= 0 || poster.Height <= 0)
        {
            return false;
        }

        var wanted = (double)expected.Width / expected.Height;
        var got = (double)poster.Width / poster.Height;
        return Math.Abs(got - wanted) / wanted <= 0.03;
    }

    // ---- B2: the grid ----

    private static async Task GridStepAsync(View v, List<Item> order)
    {
        await v.Page.GotoAsync(new Uri(v.C.Server.Address, "/").AbsoluteUri);
        await v.Page.Locator("[data-testid=timeline] [data-testid=month]").First.WaitForAsync(new LocatorWaitForOptions { Timeout = 30_000 });

        var videoMonth = BusiestVideoMonth(order);
        await CheckMonthCellsAsync(v, order, videoMonth, "B: ");
        await v.Page.Locator($"[data-month='{videoMonth}']").EvaluateAsync("e => e.scrollIntoView({ block: 'start' })");
        await TimelineCheck.WaitUntilAsync(v.Page, TimelineCheck.VisibleImagesAllLoadedScript, timeoutSeconds: 30);
        await v.ShotAsync("B-grid-posters");

        // The month of the made-up clips: two pictures and one grey cell (the broken one).
        var clipsMonth = order.First(i => i.Name == Portrait.FileName).Month;
        await CheckMonthCellsAsync(v, order, clipsMonth, "B clips: ");
        var section = v.Page.Locator($"[data-month='{clipsMonth}']");
        v.Check(await section.Locator($"[data-testid=cell-video-poster][data-asset='{order.First(i => i.Name == HalfSecond.FileName).Id}']").CountAsync() == 1
            && await section.Locator($"[data-testid=cell-video-poster][data-asset='{order.First(i => i.Name == Portrait.FileName).Id}']").CountAsync() == 1
            && await section.Locator($"[data-testid=cell-video][data-asset='{order.First(i => i.Name == Broken.FileName).Id}']").CountAsync() == 1,
            "B: the two good clips are picture cells and the broken clip is a grey cell");
        await section.EvaluateAsync("e => e.scrollIntoView({ block: 'start' })");
        await TimelineCheck.WaitUntilAsync(v.Page, TimelineCheck.VisibleImagesAllLoadedScript, timeoutSeconds: 30);
        await v.ShotAsync("B-grid-clips");

        v.Check(await v.Page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= window.innerWidth"), "B: no sideways scroll");
    }

    // The posters and grey cells of the videos in one month: the same number as the server's list says (Ready = picture + badge,
    // anything else = grey cell with the play icon and no picture). A month taller than the screen loads while the page scrolls.
    private static async Task CheckMonthCellsAsync(View v, List<Item> order, string month, string label)
    {
        var videos = order.Where(i => i.Month == month).Take(200).Where(i => i.IsVideo).ToList();
        var posters = videos.Count(i => i.Asset.Urls.Small is not null);
        var grey = videos.Count - posters;

        var section = v.Page.Locator($"[data-month='{month}']");
        await section.ScrollIntoViewIfNeededAsync();
        var posterCells = section.GetByTestId("cell-video-poster");
        var greyCells = section.GetByTestId("cell-video");

        var end = DateTime.UtcNow.AddSeconds(40);
        while (DateTime.UtcNow < end && !(await posterCells.CountAsync() == posters && await greyCells.CountAsync() == grey))
        {
            await v.Page.EvaluateAsync(
                "month => { const m = document.querySelector(`[data-month='${month}']`); const bottom = m.getBoundingClientRect().bottom; if (bottom > innerHeight) { window.scrollBy(0, Math.min(innerHeight / 2, bottom - innerHeight + 10)); } }",
                month);
            await Task.Delay(200);
        }

        var posterCount = await posterCells.CountAsync();
        var greyCount = await greyCells.CountAsync();
        v.Check(posterCount == posters && greyCount == grey,
            $"{label}{month}: {posters} video(s) with a poster and {grey} grey video cell(s) are shown (shows {posterCount} and {greyCount})");

        var pictures = await posterCells.Locator("img").CountAsync();
        var badges = await posterCells.Locator("svg.play-badge").CountAsync();
        v.Check(pictures == posterCount && badges == posterCount, $"{label}{month}: every poster cell has a picture and a play badge ({pictures} pictures, {badges} badges)");
        var greyPictures = await greyCells.Locator("img").CountAsync();
        var icons = await greyCells.Locator("svg.play-icon").CountAsync();
        v.Check(greyPictures == 0 && icons == greyCount, $"{label}{month}: every grey video cell has a play icon and no picture ({icons} icons, {greyPictures} pictures)");
    }

    // ---- B3: the viewer ----

    private static async Task ViewerStepAsync(View v, List<Item> order)
    {
        var clip = order.First(i => i.Name == Portrait.FileName);
        var index = order.IndexOf(clip);
        await OpenCellAsync(v, clip);

        const string video = "document.querySelector('[data-testid=viewer-video]')";
        var poster = await v.Page.EvaluateAsync<string>($"() => {video}.getAttribute('poster') ?? ''");
        var background = await v.Page.EvaluateAsync<string>($"() => getComputedStyle({video}).backgroundImage");
        v.Check(PathOf(poster) == PathOf(clip.Asset.Urls.Preview!), "viewer: the video's poster attribute is its preview link");
        v.Check(background.Contains(PathOf(clip.Asset.Urls.Small!), StringComparison.Ordinal), "viewer: the small picture is the video's background (shown while the preview loads)");
        var loadedWidth = await v.Page.EvaluateAsync<int>(
            $"() => new Promise((ok, bad) => {{ const i = new Image(); i.onload = () => ok(i.naturalWidth); i.onerror = () => bad(new Error('poster failed')); i.src = {video}.getAttribute('poster'); }})");
        v.Check(loadedWidth > 0, $"viewer: the poster loads ({loadedWidth} px wide)");
        v.Check(await v.Page.EvaluateAsync<bool>($"() => {video}.paused && {video}.currentTime === 0"), "viewer: the video waits at the start (paused), so the poster is what people see");
        await v.Page.WaitForTimeoutAsync(500);
        await v.ShotAsync("B-viewer-poster");

        await v.Page.EvaluateAsync($"async () => {{ const v = {video}; v.muted = true; await v.play(); }}");
        v.Check(await TimelineCheck.WaitUntilAsync(v.Page, $"() => {video}.currentTime > 0.3", timeoutSeconds: 20), "viewer: Play works (the time goes up)");
        await v.Page.EvaluateAsync($"() => {video}.pause()");

        if (v.Phone)
        {
            // A finger swipe on the picture of the video goes to the neighbour and back (task 2.7a), also with a poster.
            var nextExists = index + 1 < order.Count;
            var neighbour = order[nextExists ? index + 1 : index - 1];
            var width = v.Size.Width;
            var y = v.Size.Height * 0.65;
            await SwipeAsync(v, width * (nextExists ? 0.8 : 0.2), y, width * (nextExists ? 0.2 : 0.8), y);
            v.Check(await WaitUntilAsync(async () => await ShownIdAsync(v) == neighbour.Id, 10), $"viewer: a swipe on the video goes to the neighbour ({neighbour.Name})");
            await v.ShotAsync("B-viewer-after-swipe");
            await SwipeAsync(v, width * (nextExists ? 0.2 : 0.8), y, width * (nextExists ? 0.8 : 0.2), y);
            v.Check(await WaitUntilAsync(async () => await ShownIdAsync(v) == clip.Id, 10), "viewer: a swipe back shows the video again");
        }

        await CloseViewerAsync(v);
        v.Check(!await ViewerIsOpenAsync(v), "viewer: closed");
    }

    // ---- B4: the Trash page and Restore ----

    private static async Task TrashStepAsync(View v, List<Item> order, bool withPending)
    {
        var c = v.C;

        // A video that already has a poster goes to the trash through the API (the trash page must show its picture).
        var readyOne = order.Last(i => i.IsVideo && i.Asset.ThumbStatus == "Ready" && !Clips.Any(clip => clip.FileName == i.Name) && i.Month != BusiestVideoMonth(order));
        await c.Api.MoveToTrashAsync(readyOne.Asset.Id, c.Token);

        await Press(v, v.Page.GetByTestId("nav-trash"));
        await v.Page.WaitForURLAsync("**/trash", new PageWaitForURLOptions { Timeout = 15_000 });
        var expected = withPending ? 2 : 1;
        v.Check(await TimelineCheck.WaitUntilCountAsync(v.Page.GetByTestId("trash-item"), expected, timeoutSeconds: 20), $"trash page: shows {expected} item(s)");
        await TimelineCheck.WaitUntilAsync(v.Page, "() => [...document.querySelectorAll('[data-testid=trash-cell] img, [data-testid=trash-cell-video-poster] img')].every(i => i.complete && i.naturalWidth > 0)", timeoutSeconds: 30);

        var posterCells = v.Page.GetByTestId("trash-cell-video-poster");
        v.Check(await posterCells.CountAsync() == 1 && await posterCells.Locator("img").CountAsync() == 1 && await posterCells.Locator("svg.play-badge").CountAsync() == 1
            && await v.Page.Locator($"[data-testid=trash-item][data-asset='{readyOne.Id}'] [data-testid=trash-cell-video-poster]").CountAsync() == 1,
            $"trash page: \"{readyOne.Name}\" is a picture cell with a play badge");
        if (withPending)
        {
            var grey = v.Page.GetByTestId("trash-cell-video");
            v.Check(await grey.CountAsync() == 1 && await grey.Locator("img").CountAsync() == 0
                && await v.Page.Locator($"[data-testid=trash-item][data-asset='{c.TrashedPending!.Id}'] [data-testid=trash-cell-video]").CountAsync() == 1,
                $"trash page: \"{c.TrashedPending!.FileName}\" (still Pending) is a grey cell without a picture");
        }

        await v.ShotAsync("B-trash");

        // Restore the Pending one: it gets its poster now (Restore wakes the job).
        if (withPending)
        {
            var pending = c.TrashedPending!;
            await Press(v, v.Page.Locator($"[data-testid=trash-item][data-asset='{pending.Id}']").GetByTestId("trash-restore"));
            v.Check(await TimelineCheck.WaitUntilCountAsync(v.Page.Locator($"[data-testid=trash-item][data-asset='{pending.Id}']"), 0, timeoutSeconds: 15), "restore: the Pending video leaves the trash page");
            var made = await PollAsync(() => CopyDatabase.Text(c.Copy, "SELECT ThumbStatus FROM Assets WHERE lower(Id) = $id", ("$id", pending.Id)) == "Ready", 60);
            v.Check(made && File.Exists(ThumbPath(c.Copy, pending.Id, "small")) && File.Exists(ThumbPath(c.Copy, pending.Id, "preview")),
                $"restore: \"{pending.FileName}\" became Ready after the restore and has both poster files");
        }

        await Press(v, v.Page.Locator($"[data-testid=trash-item][data-asset='{readyOne.Id}']").GetByTestId("trash-restore"));
        v.Check(await TimelineCheck.WaitUntilCountAsync(v.Page.GetByTestId("trash-item"), 0, timeoutSeconds: 15), "restore: the trash page is empty after the restores");

        // Back in the grid: both are picture cells.
        await Press(v, v.Page.GetByTestId("nav-photos"));
        await v.Page.Locator("[data-testid=timeline] [data-testid=month]").First.WaitForAsync(new LocatorWaitForOptions { Timeout = 20_000 });
        string[] restored = withPending ? [readyOne.Id, c.TrashedPending!.Id] : [readyOne.Id];
        foreach (var id in restored)
        {
            var month = (await LoadOrderAsync(c.Api, c.Token)).First(i => i.Id == id).Month;
            await v.Page.Locator($"[data-month='{month}']").ScrollIntoViewIfNeededAsync();
            var cell = v.Page.Locator($"[data-testid=cell-video-poster][data-asset='{id}']");
            for (var attempt = 0; attempt < 40 && await cell.CountAsync() == 0; attempt++)
            {
                await v.Page.EvaluateAsync("m => { const s = document.querySelector(`[data-month='${m}']`); const b = s.getBoundingClientRect().bottom; if (b > innerHeight) window.scrollBy(0, Math.min(innerHeight / 2, b - innerHeight + 10)); }", month);
                await Task.Delay(200);
            }

            v.Check(await cell.CountAsync() == 1, $"restore: the video {id[..8]} is back in the grid as a picture cell");
        }
    }

    // ----- Talking to the page -----

    private static Task Press(View v, ILocator locator) => v.Phone ? locator.TapAsync() : locator.ClickAsync();

    private static async Task OpenCellAsync(View v, Item item)
    {
        await v.Page.Locator($"[data-month='{item.Month}']").ScrollIntoViewIfNeededAsync();
        var cell = v.Page.Locator($"[data-testid=timeline] [data-asset='{item.Id}']");
        await TimelineCheck.WaitUntilCountAsync(cell, 1, timeoutSeconds: 30);
        await cell.EvaluateAsync("e => e.scrollIntoView({ block: 'center' })");
        await v.Page.WaitForTimeoutAsync(300);
        await Press(v, cell);
        await v.Page.GetByTestId("viewer").WaitForAsync(new LocatorWaitForOptions { Timeout = 15_000 });
        await WaitUntilAsync(async () => await ShownIdAsync(v) == item.Id, 10);
        await TimelineCheck.WaitUntilAsync(v.Page, "() => { const e = document.querySelector('[data-testid=viewer-video]'); return !!e && e.readyState >= 1; }", timeoutSeconds: 30);
    }

    private static async Task CloseViewerAsync(View v)
    {
        if (await ViewerIsOpenAsync(v))
        {
            await Press(v, v.Page.GetByTestId("viewer-close"));
        }

        await WaitUntilAsync(async () => !await ViewerIsOpenAsync(v), 10);
        await v.Page.WaitForTimeoutAsync(300);
    }

    private static async Task<bool> ViewerIsOpenAsync(View v) => await v.Page.GetByTestId("viewer").CountAsync() > 0;

    private static async Task<string?> ShownIdAsync(View v)
    {
        var stage = v.Page.GetByTestId("viewer-stage");
        return await stage.CountAsync() == 0 ? null : await stage.GetAttributeAsync("data-asset");
    }

    // A real finger movement (Chrome DevTools touch events): about a third of a second, the finger rests before it lifts.
    private static async Task SwipeAsync(View v, double fromX, double fromY, double toX, double toY)
    {
        await TouchAsync(v, "touchStart", fromX, fromY);
        const int steps = 8;
        for (var i = 1; i <= steps; i++)
        {
            await Task.Delay(30);
            await TouchAsync(v, "touchMove", fromX + ((toX - fromX) * i / steps), fromY + ((toY - fromY) * i / steps));
        }

        await Task.Delay(120);
        await TouchAsync(v, "touchEnd", null, null);
        await Task.Delay(200);
    }

    private static Task TouchAsync(View v, string type, double? x, double? y) =>
        v.Cdp!.SendAsync("Input.dispatchTouchEvent", new Dictionary<string, object>
        {
            ["type"] = type,
            ["touchPoints"] = x is null ? Array.Empty<object>() : [new { x = x.Value, y = y!.Value }],
        });

    // ----- The server's list, the log, the copy's files -----

    // Every item in the order of the grid: months newest first, inside a month newest first (the server's truth).
    private static async Task<List<Item>> LoadOrderAsync(DevApi api, CancellationToken cancellationToken)
    {
        var order = new List<Item>();
        foreach (var bucket in await api.GetBucketsAsync(cancellationToken))
        {
            order.AddRange((await api.GetMonthAsync(bucket.Month, cancellationToken)).Select(asset => new Item(bucket.Month, asset)));
        }

        return order;
    }

    // The month with the most videos (not the month of the made-up clips: it has only 3).
    private static string BusiestVideoMonth(List<Item> order) =>
        order.Where(i => i.IsVideo && !Clips.Any(clip => clip.FileName == i.Name))
            .GroupBy(i => i.Month).OrderByDescending(g => g.Count()).First().Key;

    // The server writes its start-up lines at once, but the log file is filled from a pipe: wait a moment for the line.
    private static async Task<string?> WaitForLogLineAsync(CopyServer server, string text)
    {
        var end = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            var line = server.ReadLog().FirstOrDefault(l => l.Contains(text, StringComparison.Ordinal));
            if (line is not null || DateTime.UtcNow > end)
            {
                return line;
            }

            await Task.Delay(200);
        }
    }

    // thumbs/<first 2 characters of the id>/<id>-small.webp (ThumbnailPaths in Core builds the same name).
    private static string ThumbPath(StorageCopy copy, string id, string size) =>
        Path.Combine(copy.StorageRoot, "thumbs", id[..2], $"{id}-{size}.webp");

    private static string PathOf(string url) => new Uri(new Uri("http://server.invalid"), url).AbsolutePath;

    private static async Task<bool> WaitUntilAsync(Func<Task<bool>> condition, int seconds)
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

    private static async Task<bool> PollAsync(Func<bool> condition, int seconds)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(500);
        }

        return condition();
    }
}
