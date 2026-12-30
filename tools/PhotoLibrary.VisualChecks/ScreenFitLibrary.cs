using System.Net.Http.Json;
using ImageMagick;
using ImageMagick.Drawing;
using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.Contracts.Admin.Users;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.VisualChecks.Phone;
using PhotoLibrary.VisualChecks.Accounts;

namespace PhotoLibrary.VisualChecks;

/// <summary>
/// The small made-up library of check 3.R and 3.R-web, on its own new server (<see cref="CopyServer"/> on a new empty folder; the dev
/// <c>.devdata</c> is never opened). Photos in several months, one tall month, a video (when FFmpeg is on the PATH), a photo with a very long
/// file name, and a few items that can be moved to the trash and back, so the check can see the Trash page both full and empty.
/// </summary>
public sealed class ScreenFitLibrary : IAsyncDisposable
{
    /// <summary>
    /// A login that lasts the whole run (one day). The emulator run is long: with the normal short access token the app refreshes its
    /// login and the saved copy of the login (put back before every pretend phone) goes stale, and the check's own API calls get 401.
    /// </summary>
    private static readonly string[] LongLogin = [
        "--Auth:AccessTokenMinutes", "1440",
        "--PairingAddresses:0", "http://127.0.0.1:5999", // the "Connect a phone" page needs an address that is not localhost
        "--MaxAssetsPerChange", "51", // one less than the library has: the question (above 50) and the sentence about the limit are both seen
    ];

    public const int TallMonthCount = 48;
    public const int TrashedCount = 3;

    private static readonly (int Year, int Month)[] SinglePhotoMonths = [(2025, 7), (2025, 6), (2025, 5), (2025, 3), (2025, 2)];
    private static readonly (int Year, int Month) TallMonth = (2025, 4);
    private static readonly (int Year, int Month) VideoMonth = (2025, 8);
    private static readonly (int Year, int Month) LongNameMonth = (2025, 1);

    private readonly CheckRun _run;
    private readonly CancellationToken _token;
    private DevCredentials _member = null!;

    private ScreenFitLibrary(CheckRun run, StorageCopy copy, CopyServer server, DevApi api, CancellationToken token)
    {
        _run = run;
        Copy = copy;
        Server = server;
        Api = api;
        _token = token;
    }

    public StorageCopy Copy { get; }

    /// <summary>The admin of this server (a made-up name and password), for the web check's admin pages.</summary>
    public DevCredentials AdminCredentials { get; private set; } = null!;

    public CopyServer Server { get; private set; }

    public DevApi Api { get; private set; }

    /// <summary>The name of the photo that has a very long file name (it is in the library under this name).</summary>
    public string LongFileName { get; private set; } = "";

    /// <summary>True when a video was added (FFmpeg was found).</summary>
    public bool HasVideo { get; private set; }

    /// <summary>The ids of the items that are in the trash now.</summary>
    public IReadOnlyList<Guid> Trashed { get; private set; } = [];

    /// <summary>The ids of items of the tall month that can be moved to the trash (the check never touches the others).</summary>
    public IReadOnlyList<Guid> TrashCandidates { get; private set; } = [];

    /// <summary>The number of items in the library, trash included.</summary>
    public int ItemCount { get; private set; }

    /// <summary>Makes the empty server and the library. <paramref name="member"/> is set up as the first (member) user.</summary>
    public static async Task<ScreenFitLibrary> CreateAsync(
        CheckRun run, string repoRoot, DevCredentials member, string serverName, FfmpegTools? ffmpeg, CancellationToken token, params string[] extraArguments)
    {
        var copy = StorageCopy.CreateEmpty(StorageCopy.DefaultParent, StorageCopy.PrefixOfCheck3R);
        CopyServer? server = null;
        CheckAccounts? accounts = null;
        try
        {
            server = await CopyServer.StartAsync(repoRoot, copy, [.. LongLogin, .. extraArguments], token);
            using (var setupHttp = new HttpClient { BaseAddress = server.Address })
            {
                accounts = await CheckAccounts.SetUpAsync(setupHttp, member, serverName, token);
                run.Check(true, $"The check's own server \"{serverName}\" is set up: an member and the dev user as a member, made by an invite (a small new library; nothing from .devdata)");
            }

            var http = new HttpClient { BaseAddress = server.Address, Timeout = TimeSpan.FromMinutes(5) };
            var api = await DevApi.LoginAsync(http, member, token);
            var library = new ScreenFitLibrary(run, copy, server, api, token) { _member = member, AdminCredentials = accounts!.Admin };
            await library.FillAsync(http, ffmpeg);
            return library;
        }
        catch
        {
            if (server is not null)
            {
                await server.DisposeAsync();
            }

            copy.Delete();
            throw;
        }
    }

    /// <summary>
    /// Gives the member a storage limit, worked out from what is stored now (null: no limit), so the check can see every state of
    /// "Your storage" on the Settings tab (task 5.5). The admin of the check's own server does it, as on the Users page.
    /// </summary>
    public async Task SetMemberLimitAsync(Func<long, long?> limitFromUsed, CancellationToken token)
    {
        using var http = new HttpClient { BaseAddress = Server.Address };
        using var login = await http.PostAsJsonAsync(
            "api/v1/auth/login",
            new LoginRequest { UserName = AdminCredentials.UserName, Password = AdminCredentials.Password, DeviceName = CheckAccounts.AdminDeviceName },
            token);
        var accessToken = (await login.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<TokenResponse>(token))!.AccessToken;
        http.DefaultRequestHeaders.Authorization = new("Bearer", accessToken);
        var users = await http.GetFromJsonAsync<List<AdminUserItem>>("api/v1/admin/users", token);
        var member = users!.Single(user => user.UserName == _member.UserName);
        using var answer = await http.PutAsJsonAsync($"api/v1/admin/users/{member.Id}/quota", new SetQuotaRequest { QuotaBytes = limitFromUsed(member.UsedBytes) }, token);
        answer.EnsureSuccessStatusCode();
    }

    /// <summary>A second, EMPTY server ("Other PC"): another ServerId, for the question "Connect to a different server?".</summary>
    public static async Task<(StorageCopy Copy, CopyServer Server)> CreateEmptyServerAsync(
        CheckRun run, string repoRoot, string serverName, CancellationToken token)
    {
        var copy = StorageCopy.CreateEmpty(StorageCopy.DefaultParent, StorageCopy.PrefixOfCheck3R);
        CopyServer? server = null;
        try
        {
            server = await CopyServer.StartAsync(repoRoot, copy, LongLogin, token);
            using var http = new HttpClient { BaseAddress = server.Address };
            using var setup = await http.PostAsJsonAsync(
                "api/v1/setup", new SetupRequest { UserName = "otheradmin", Password = Guid.NewGuid().ToString("N") + "Aa1", ServerName = serverName }, token);
            run.Check(setup.IsSuccessStatusCode, $"A second small server \"{serverName}\" (another ServerId) is set up");
            return (copy, server);
        }
        catch
        {
            if (server is not null)
            {
                await server.DisposeAsync();
            }

            copy.Delete();
            throw;
        }
    }

    private async Task FillAsync(HttpClient http, FfmpegTools? ffmpeg)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Copy.Folder, "pictures")).FullName;
        var files = new List<(string Path, DateTime Taken)>();
        var index = 0;
        foreach (var (year, month) in SinglePhotoMonths)
        {
            files.Add((MakePicture(folder, $"Picture-{index:D3}.jpg", index++, 480, 360), new DateTime(year, month, 15, 12, 0, 0, DateTimeKind.Utc)));
        }

        // One tall month: a few rows of tiny pictures, so the page has to scroll.
        for (var i = 0; i < TallMonthCount; i++)
        {
            files.Add((MakePicture(folder, $"Picture-{index:D3}.jpg", index++, 64, 48), new DateTime(TallMonth.Year, TallMonth.Month, 1 + i % 28, 8 + i / 28, i % 60, 0, DateTimeKind.Utc)));

            // About 1 MB each (empty bytes after the end of the picture), so that "Your storage" (task 5.5) shows real numbers.
            await using var padding = new FileStream(files[^1].Path, FileMode.Append);
            await padding.WriteAsync(new byte[1024 * 1024], _token);
        }

        // A very long file name (the viewer's Download message shows it). Windows paths stop at 260 characters, so the name has 120.
        LongFileName = "A-photo-with-a-very-very-long-file-name-that-goes-on-and-on-and-on-to-see-what-the-download-message-does-with-it-".Replace(" ", "-")[..110] + ".jpg";
        files.Add((MakePicture(folder, LongFileName, index++, 480, 360), new DateTime(LongNameMonth.Year, LongNameMonth.Month, 10, 12, 0, 0, DateTimeKind.Utc)));

        if (ffmpeg is not null)
        {
            var clip = Path.Combine(folder, "Clip-001.mp4");
            await ffmpeg.MakeClipAsync(clip, 3, 640, 360, turnedBy90: false, _token);
            files.Add((clip, new DateTime(VideoMonth.Year, VideoMonth.Month, 5, 12, 0, 0, DateTimeKind.Utc)));
            HasVideo = true;
        }

        foreach (var (path, taken) in files)
        {
            await TusUpload.UploadAsync(http, path, taken, _token);
        }

        ItemCount = files.Count;
        await WaitForThumbnailsAsync();

        TrashCandidates = (await Api.GetMonthAsync(MonthKey(TallMonth), _token)).Take(TrashedCount).Select(item => item.Id).ToList();
        _run.Check(TrashCandidates.Count == TrashedCount, $"The library has {ItemCount} items: {SinglePhotoMonths.Length} single photos, {TallMonthCount} in one tall month, a photo with a {LongFileName.Length}-character name{(HasVideo ? ", a video" : " (no video: FFmpeg was not found)")}");
    }

    private async Task WaitForThumbnailsAsync()
    {
        var stopAt = DateTime.UtcNow.AddSeconds(150);
        var ready = 0;
        while (DateTime.UtcNow < stopAt)
        {
            ready = 0;
            foreach (var month in await Api.GetMonthsAsync(_token))
            {
                ready += (await Api.GetMonthAsync(month, _token)).Count(item => item.ThumbStatus == "Ready");
            }

            if (ready == ItemCount)
            {
                return;
            }

            await Task.Delay(1000, _token);
        }

        _run.Check(false, $"Only {ready} of {ItemCount} items have thumbnails after 150 s");
    }

    public static string TallMonthKey => MonthKey(TallMonth);

    public static string MonthKey((int Year, int Month) month) => $"{month.Year:D4}-{month.Month:D2}";

    /// <summary>Moves the trash candidates to the trash (the Trash page is full). Does nothing when they are in the trash already.</summary>
    public async Task FillTrashAsync()
    {
        foreach (var id in TrashCandidates.Except(Trashed))
        {
            await Api.MoveToTrashAsync(id, _token);
        }

        Trashed = TrashCandidates;
    }

    /// <summary>Brings every trashed item back (the Trash page is empty).</summary>
    public async Task EmptyTrashByRestoringAsync()
    {
        foreach (var id in Trashed)
        {
            await Api.RestoreAsync(id, _token);
        }

        Trashed = [];
    }

    /// <summary>Stops the server and starts a new one on the same folder (same ServerId, a new port). Returns the new address.</summary>
    public async Task<Uri> RestartServerAsync(string repoRoot)
    {
        await Server.StopKeepingCopyAsync();
        Server = await CopyServer.StartAsync(repoRoot, Copy, LongLogin, _token);
        Api = await DevApi.LoginAsync(new HttpClient { BaseAddress = Server.Address, Timeout = TimeSpan.FromMinutes(5) }, _member, _token);
        return Server.Address;
    }

    public async ValueTask DisposeAsync()
    {
        await Server.DisposeAsync();
        Copy.Delete();
    }

    /// <summary>
    /// A warm, bright colour for picture number <paramref name="index"/> (green, orange, pink, teal ...: nothing blue or purple, so a picture never blends into the
    /// app's blue buttons or purple bars in a screenshot). (No two pictures are the same file: MakePicture also draws the number of the picture.)
    /// </summary>
    public static (byte R, byte G, byte B) PictureColor(int index)
    {
        var hue = ((index * 47) % 150) + (index % 7 == 0 ? 330 : 0);
        var h = (hue % 360) / 60.0;
        const double s = 0.55, v = 0.85;
        var c = v * s;
        var x = c * (1 - Math.Abs((h % 2) - 1));
        var m = v - c;
        var (r1, g1, b1) = h switch { < 1 => (c, x, 0.0), < 2 => (x, c, 0.0), < 3 => (0.0, c, x), < 4 => (0.0, x, c), < 5 => (x, 0.0, c), _ => (c, 0.0, x) };
        byte Pack(double value, int bits) => (byte)((((int)Math.Round((value + m) * 255) & 0xFC) | bits));
        return (Pack(r1, index & 3), Pack(g1, (index >> 2) & 3), Pack(b1, (index >> 4) & 3));
    }

    internal static string MakePicture(string folder, string fileName, int index, int width, int height)
    {
        var (r, g, b) = PictureColor(index);
        using var image = new MagickImage(new MagickColor(r, g, b), (uint)width, (uint)height);
        // A lighter band across the middle: a picture that is one flat colour hides the edges of its cell in a screenshot.
        new Drawables().FillColor(new MagickColor((byte)(r / 2), (byte)(g / 2), (byte)(b / 2))).Rectangle(width / 8, height / 3, width - (width / 8), height - (height / 3)).Draw(image);
        // The number of the picture as 8 black and white squares along the bottom: no two pictures are the same file, whatever the colours do.
        var square = Math.Max(2, width / 16);
        var bits = new Drawables();
        for (var bit = 0; bit < 8; bit++)
        {
            bits.FillColor(((index >> bit) & 1) == 1 ? MagickColors.White : MagickColors.Black).Rectangle(square * (bit + 1), height - (square * 2), square * (bit + 2), height - square);
        }

        bits.Draw(image);
        image.Quality = 85;
        var file = Path.Combine(folder, fileName);
        image.Write(file, MagickFormat.Jpeg);
        return file;
    }
}
