using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.VisualChecks.Accounts;
using PhotoLibrary.VisualChecks.Windows;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 4.8d, the video steps of check 4.1 Part B: the INSTALLED service makes video pictures with the FFmpeg the installer brought.
/// B10b new install, B12 an update over an install without FFmpeg, B13 (what uninstall keeps).
/// </summary>
public sealed partial class InstalledServiceCheck
{
    /// <summary>
    /// True when the server's log says at least once which FFmpeg it found, and every such line names <paramref name="ffmpegExe"/>.
    /// The server writes "FFmpeg found: &lt;version&gt; (&lt;path&gt;)".
    /// </summary>
    public static bool NamesOnlyThisFfmpeg(IReadOnlyList<string> logLines, string ffmpegExe)
    {
        var found = logLines.Where(line => line.Contains("FFmpeg found:", StringComparison.Ordinal)).ToList();
        return found.Count > 0 && found.All(line => line.Contains($"({ffmpegExe})", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The videos among the items of a list. The server writes the type as "Video".</summary>
    public static IReadOnlyList<AssetSummary> VideosOf(IEnumerable<AssetSummary> items) =>
        items.Where(item => item.Type.Equals("video", StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>The SHA-256 of every file under a folder, by its path inside that folder.</summary>
    public static IReadOnlyDictionary<string, string> Fingerprints(string folder)
    {
        var all = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(folder))
        {
            return all;
        }

        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            all[Path.GetRelativePath(folder, file)] = Fingerprint(file);
        }

        return all;
    }

    /// <summary>The files of <paramref name="before"/> that are gone or different in <paramref name="after"/>.</summary>
    public static IReadOnlyList<string> GoneOrChanged(IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> after) =>
        before.Where(file => !after.TryGetValue(file.Key, out var now) || now != file.Value).Select(file => file.Key).Order().ToList();

    private static string Fingerprint(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    [SupportedOSPlatform("windows")]
    private sealed partial class PartB
    {
        private const string MemberUser = "check-member";

        private static readonly string OwnFfmpeg = Path.Combine(InstalledNames.ProgramFolder, "ffmpeg", "ffmpeg.exe");

        private readonly DevCredentials _member = DevCredentials.Create(MemberUser, CheckAccounts.MadeUpPassword());

        /// <summary>The SHA-256 of every file the check uploaded.</summary>
        private readonly List<string> _uploaded = [];

        private FfmpegTools? _tools;

        // ---------- B10b: a new install makes video pictures ----------

        private async Task NewInstallVideosAsync()
        {
            _tools = FfmpegTools.FindOnPath()
                ?? throw new VisualCheckException("B10b ffmpeg and ffprobe must be on the PATH of this computer (they make the test videos).");
            var machinePath = Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine) ?? "";
            run.Note(WindowsServiceCheck.PathWithoutFfmpeg(machinePath).Split(';').Length == machinePath.Split(';', StringSplitOptions.RemoveEmptyEntries).Length
                ? "the computer's (service's) PATH holds no FFmpeg; the test videos are made with the FFmpeg of this user's PATH"
                : "the computer's PATH holds an FFmpeg too: the log lines below show which one the service used");

            await CheckAccounts.AddMemberAsync(_http, DevCredentials.Create(AdminUser, AdminPassword), _member, cancellationToken);
            using var member = await MemberAsync();
            await UploadAsync(member.Http, await ClipAsync("new-h264.mp4", "libx264", "h264", 640, 360));
            await UploadAsync(member.Http, await ClipAsync("new-hevc.mov", "libx265", "hevc", 480, 360));
            await UploadAsync(member.Http, await ClipAsync("new-photo.jpg", "mjpeg", "mjpeg", 800, 600));

            var items = await WaitForItemsAsync(member.Api, all => all.Count == 3 && all.All(item => item.ThumbStatus == "Ready"));
            run.Check(items.Count == 3 && items.All(item => item.ThumbStatus == "Ready"),
                $"B10b the H.264 MP4, the HEVC MOV and the photo are Ready ({Describe(items)})");
            await CheckPicturesAsync(member.Http, items, "B10b");
            CheckMadeByTheService(items, "B10b");
            var log = LibraryLog();
            run.Check(NamesOnlyThisFfmpeg(log, OwnFfmpeg), $"B10b the service's log names the FFmpeg the installer brought ({OwnFfmpeg})");
            NoteFfmpegLines(log);
        }

        // ---------- B12: an update over an install without FFmpeg ----------

        /// <summary>Makes the installation look like 0.2.1 (no "ffmpeg" folder) and uploads two videos that must stay waiting.</summary>
        private async Task RemoveFfmpegAndUploadAsync()
        {
            await WindowsMachine.RunAsync("sc.exe", ["stop", InstalledNames.ServiceName], cancellationToken);
            var status = await WaitForStateAsync(ServiceStatus.Stopped, TimeSpan.FromSeconds(30));
            run.Check(status.State == ServiceStatus.Stopped, $"B12 the service is stopped ({status})");
            Directory.Delete(Path.GetDirectoryName(OwnFfmpeg)!, recursive: true);
            var linesBefore = LibraryLog().Count;
            await WindowsMachine.RunAsync("sc.exe", ["start", InstalledNames.ServiceName], cancellationToken);
            status = await WaitForRunningAsync(TimeSpan.FromSeconds(60));
            var info = await WaitForInfoAsync(TimeSpan.FromSeconds(60));
            run.Check(status.State == ServiceStatus.Running && info is not null && !File.Exists(OwnFfmpeg),
                "B12 the installation without its \"ffmpeg\" folder (like 0.2.1) runs");

            using var member = await MemberAsync();
            await UploadAsync(member.Http, await ClipAsync("old-h264.mp4", "libx264", "h264", 320, 240));
            await UploadAsync(member.Http, await ClipAsync("old-hevc.mov", "libx265", "hevc", 360, 480));

            // Long enough for a server that has FFmpeg to make both pictures several times over.
            await Task.Delay(TimeSpan.FromSeconds(20), cancellationToken);
            var videos = VideosOf(await ItemsAsync(member.Api));
            run.Check(videos.Count == 4 && videos.Count(item => item.ThumbStatus == "Pending" && item.Urls.Small is null) == 2,
                $"B12 without FFmpeg the two new videos stay waiting (Pending), the two old ones keep their pictures ({Describe(videos)})");
            var report = await ReportAsync();
            run.Check(report is { VideosPending: 2, VideosFailed: 0 },
                $"B12 the admin Report: 2 videos waiting, 0 failed (waiting {report.VideosPending}, failed {report.VideosFailed})");
            var log = LibraryLog().Skip(linesBefore).ToList();
            run.Check(log.Any(line => line.Contains("FFmpeg not found", StringComparison.Ordinal))
                && !log.Any(line => line.Contains("FFmpeg found:", StringComparison.Ordinal)), "B12 the service's log says \"FFmpeg not found\"");
        }

        /// <summary>After the installer ran again: the waiting videos get their pictures with nothing else done.</summary>
        private async Task CheckRepairedAsync(int logLinesBeforeUpdate)
        {
            run.Check(File.Exists(OwnFfmpeg), $"B12 the update put FFmpeg back ({OwnFfmpeg})");
            using var member = await MemberAsync();
            var items = await WaitForItemsAsync(member.Api, all => all.Count == 5 && all.All(item => item.ThumbStatus == "Ready"));
            run.Check(items.Count == 5 && items.All(item => item.ThumbStatus == "Ready"),
                $"B12 after the update the waiting videos get their pictures by themselves ({Describe(items)})");
            await CheckPicturesAsync(member.Http, items, "B12");
            CheckMadeByTheService(items, "B12");
            var report = await ReportAsync();
            run.Check(report is { VideosReady: 4, VideosPending: 0, VideosFailed: 0 },
                $"B12 the admin Report: 4 videos ready, 0 waiting, 0 failed (ready {report.VideosReady}, waiting {report.VideosPending}, failed {report.VideosFailed})");
            var log = LibraryLog().Skip(logLinesBeforeUpdate).ToList();
            run.Check(NamesOnlyThisFfmpeg(log, OwnFfmpeg), "B12 after the update the service's log names the installed FFmpeg again");
            NoteFfmpegLines(log);
        }

        // ---------- B13: what uninstall keeps ----------

        private void CheckKeptAfterUninstall(IReadOnlyDictionary<string, string> originalsBefore, IReadOnlyDictionary<string, string> thumbsBefore)
        {
            run.Check(!File.Exists(OwnFfmpeg) && !Directory.Exists(Path.GetDirectoryName(OwnFfmpeg)), "B13 FFmpeg is gone (the \"ffmpeg\" folder of the program)");

            var originals = Fingerprints(Path.Combine(library, "library"));
            var goneOriginals = GoneOrChanged(originalsBefore, originals);
            run.Check(originalsBefore.Count == 5 && goneOriginals.Count == 0 && _uploaded.All(originals.Values.Contains),
                $"B13 the photo and the 4 videos are KEPT, byte for byte what was uploaded ({originalsBefore.Count} originals, {goneOriginals.Count} gone or changed)");

            var goneThumbs = GoneOrChanged(thumbsBefore, Fingerprints(Path.Combine(library, "thumbs")));
            run.Check(thumbsBefore.Count == 10 && goneThumbs.Count == 0,
                $"B13 the thumbnails are KEPT ({thumbsBefore.Count} files, {goneThumbs.Count} gone or changed)");
        }

        // ---------- helpers ----------

        private sealed record Member(HttpClient Http, DevApi Api) : IDisposable
        {
            public void Dispose() => Http.Dispose();
        }

        private async Task<Member> MemberAsync()
        {
            var http = new HttpClient { BaseAddress = Address, Timeout = TimeSpan.FromSeconds(60) };
            return new Member(http, await DevApi.LoginAsync(http, _member, cancellationToken));
        }

        private async Task<PhotoLibrary.Contracts.Admin.LibraryReportResponse> ReportAsync()
        {
            using var http = new HttpClient { BaseAddress = Address, Timeout = TimeSpan.FromSeconds(60) };
            var admin = await DevApi.LoginAsync(http, DevCredentials.Create(AdminUser, AdminPassword), cancellationToken);
            return await admin.GetLibraryReportAsync(cancellationToken);
        }

        /// <summary>Makes one test file with the FFmpeg of this computer and checks that its codec is the one asked for.</summary>
        private async Task<string> ClipAsync(string name, string encoder, string codec, int width, int height)
        {
            var file = Path.Combine(tempFolder, "clips", name);
            await _tools!.MakeClipAsync(file, encoder == "mjpeg" ? 0.04 : 2, width, height, turnedBy90: false, cancellationToken, encoder);
            var made = await _tools.ReadCodecAsync(file, cancellationToken);
            if (made != codec)
            {
                throw new VisualCheckException($"The test file {name} has the codec {made}, not {codec}.");
            }

            return file;
        }

        private async Task UploadAsync(HttpClient http, string file)
        {
            await TusUpload.UploadAsync(http, file, DateTime.UtcNow, cancellationToken);
            _uploaded.Add(Fingerprint(file));
        }

        private async Task<List<AssetSummary>> ItemsAsync(DevApi api)
        {
            var items = new List<AssetSummary>();
            foreach (var month in await api.GetMonthsAsync(cancellationToken))
            {
                items.AddRange((await api.GetFirstPageAsync(month, cancellationToken)).Items);
            }

            return items;
        }

        private async Task<List<AssetSummary>> WaitForItemsAsync(DevApi api, Func<List<AssetSummary>, bool> done)
        {
            var clock = Stopwatch.StartNew();
            while (true)
            {
                var items = await ItemsAsync(api);
                if (done(items) || clock.Elapsed > TimeSpan.FromSeconds(120))
                {
                    run.Note($"waited {clock.Elapsed.TotalSeconds:0.0} s for the pictures");
                    return items;
                }

                await Task.Delay(500, cancellationToken);
            }
        }

        private static string Describe(IEnumerable<AssetSummary> items) =>
            string.Join(", ", items.Select(item => $"{item.OriginalFileName} {item.ThumbStatus}"));

        private async Task CheckPicturesAsync(HttpClient http, IReadOnlyList<AssetSummary> items, string step)
        {
            var good = 0;
            foreach (var item in items)
            {
                if (await IsWebPAsync(http, item.Urls.Small) && await IsWebPAsync(http, item.Urls.Preview))
                {
                    good++;
                }
            }

            run.Check(items.Count > 0 && good == items.Count, $"{step} both picture links of every item answer with a WebP ({good} of {items.Count})");
        }

        private async Task<bool> IsWebPAsync(HttpClient http, string? link)
        {
            if (link is null)
            {
                return false;
            }

            using var answer = await http.GetAsync(link, cancellationToken);
            return answer.IsSuccessStatusCode && answer.Content.Headers.ContentType?.MediaType == "image/webp";
        }

        /// <summary>A file made by the service belongs to the service's account: not to the person at the PC, not to Administrators.</summary>
        private void CheckMadeByTheService(IReadOnlyList<AssetSummary> items, string step)
        {
            var service = WindowsMachine.ServiceSid(InstalledNames.ServiceName);
            var files = items.SelectMany(item => Directory.GetFiles(Path.Combine(library, "thumbs"), $"{item.Id:D}-*.webp", SearchOption.AllDirectories)).ToList();
            var owners = files.Select(file => (SecurityIdentifier?)new FileInfo(file).GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)))
                .Distinct().ToList();
            run.Check(files.Count == items.Count * 2 && owners.Count == 1 && owners[0] == service,
                $"{step} every thumbnail file belongs to {InstalledNames.ServiceAccount}: the service made it ({files.Count} files, owner(s) {string.Join(", ", owners)})");
        }

        /// <summary>The lines of the library's own log files (the server still writes to the newest one).</summary>
        private List<string> LibraryLog()
        {
            var folder = Path.Combine(library, "logs");
            if (!Directory.Exists(folder))
            {
                return [];
            }

            var lines = new List<string>();
            foreach (var file in Directory.GetFiles(folder, "*.log").Order(StringComparer.OrdinalIgnoreCase))
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                lines.AddRange(reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries));
            }

            return lines;
        }

        private void NoteFfmpegLines(IEnumerable<string> lines)
        {
            foreach (var line in lines.Where(line => line.Contains("FFmpeg", StringComparison.Ordinal)).TakeLast(2))
            {
                run.Note("service log: " + line.Trim());
            }
        }
    }
}
