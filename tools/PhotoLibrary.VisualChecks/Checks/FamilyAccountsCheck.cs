using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using PhotoLibrary.Contracts.Admin;
using PhotoLibrary.Contracts.Admin.Users;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.VisualChecks.Accounts;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 4.6 (family accounts). So far only <b>Part A, the admin's web pages</b> (step 4.6e); Part B, the phone, comes with 4.6g.
/// It never opens <c>.devdata</c>: it starts its own small NEW server (<see cref="CopyServer"/>, temp folder prefix <c>4.6-</c>) with the
/// admin <c>check-admin</c> and three members made by invites: the dev user (3 photos and a clip, one photo in the trash), a made-up
/// <c>check-anna</c> (2 photos) and an empty <c>check-ben</c>. Everything is read through the real web pages in headless Chrome at
/// 1280 x 800 and 390 x 844 (touch).
/// <para>
/// Desktop: the admin's top bar, the redirects of Photos / Trash / Connect a phone, the list's numbers equal what was uploaded and what
/// the API says, a quota set (also lower than used: the warning) and removed (the member's <c>server/status</c> follows), a bad quota, turn
/// off (the member's open page goes to Login with the "turned off" words within one request, a right password says the same), turn on,
/// sign out of all phones, reset password (not the same, too short, Enter submits; the old password stops), delete blocked and allowed, the
/// report page holds no file name, the admin's token gets 403 for every photo address, a member sees "Page not found" for the admin pages,
/// "Change password" for a member and for the admin. Phone size: cards instead of the table, dialogs inside the screen, nothing sticks out,
/// buttons at least 44 px high. No console errors at the end.
/// </para>
/// </summary>
public sealed partial class FamilyAccountsCheck : IVisualCheck
{
    private const string ServerName = "Family PC";
    private static readonly LocatorWaitForOptions Opts = new() { Timeout = 30_000 };
    private static readonly LocatorWaitForOptions Gone = new() { State = WaitForSelectorState.Hidden, Timeout = 30_000 };

    public string Name => "4.6";

    public string Description =>
        "Family accounts. Part A (web): the admin's users page (numbers, quota, turn off / on, reset password, sign out, delete rules), the report page, "
        + "\"Change password\", redirects, the admin gets 403 for every photo address, desktop and phone size. "
        + "Part B (the phone, --device): invite QR, \"Create your account\", backup into the member's own folder, admin on the phone, "
        + "turned-off account, \"Change password\", sign out of all phones (PL_CHECK_46_PARTS=A,B)";

    public bool NeedsLogin => false;

    private CheckRun _run = null!;
    private Uri _server = null!;
    private HttpClient _anonymous = null!;
    private HttpClient _adminApi = null!;
    private DevCredentials _admin = null!;
    private DevCredentials _member = null!;
    private DevCredentials _anna = null!;
    private DevCredentials _ben = null!;
    private readonly List<string> _uploadedNames = [];
    private readonly Dictionary<string, long> _bytesOf = [];
    private string _firstMonth = "";
    private Guid _firstAssetId;
    private string _firstSignedLink = "";
    private string _copyFolder = "";

    public async Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken)
    {
        if (!DevCredentials.TryRead(DevCredentials.ReadFromEnvironment, out var credentials, out var credentialsError))
        {
            throw new VisualCheckException(credentialsError);
        }

        _run = run;
        _member = credentials!;
        var repoRoot = TempServer.FindRepoRoot(AppContext.BaseDirectory);

        var leftovers = StorageCopy.DeleteLeftovers(StorageCopy.DefaultParent);
        if (leftovers > 0)
        {
            run.Note($"deleted {leftovers} leftover temp folder(s) of an earlier run that crashed");
        }

        if (Wants("A"))
        {
            await PartAAsync(repoRoot, cancellationToken);
        }

        if (Wants("B"))
        {
            await PartBAsync(repoRoot, cancellationToken);
        }

        if (!(Wants("A") && Wants("B")))
        {
            run.Note("PL_CHECK_46_PARTS picked only some parts: this is NOT a formal run");
        }

        run.Check(StorageCopy.FindLeftovers(StorageCopy.DefaultParent).Count == 0, "No temp copy is left behind");
    }

    private async Task PartAAsync(string repoRoot, CancellationToken cancellationToken)
    {
        var run = _run;
        var copy = StorageCopy.CreateEmpty(StorageCopy.DefaultParent, StorageCopy.PrefixOfCheck46);
        CopyServer? server = null;
        try
        {
            // A long login (2 hours), so a slow run never meets an access token that ended; many logins a minute from this computer.
            server = await CopyServer.StartAsync(
                repoRoot, copy,
                ["--Auth:AccessTokenMinutes", "120", "--Auth:LoginAttemptsPerMinute", "1000", "--PairingAddresses:0", FixedInviteAddress, .. HttpsArguments], cancellationToken);
            _server = server.Address;
            _anonymous = new HttpClient { BaseAddress = server.Address };
            await SetUpFamilyAsync(copy, cancellationToken);

            await DesktopAsync(cancellationToken);
            await PhoneAsync(cancellationToken);
            _copyFolder = copy.StorageRoot;
            await RecoveryAsync(cancellationToken); // task 4.10b: LAST, it changes the admin's password and signs the admin out
        }
        finally
        {
            _anonymous?.Dispose();
            _adminApi?.Dispose();
            if (server is not null)
            {
                await server.DisposeAsync();
                run.Check(server.ProcessGone && server.PortFree, "The check's server is stopped and its port is free");
                run.Check(server.FolderDeleted, "The temp folder is deleted");
            }
        }

        _run.CheckBrowserErrors();
    }

    // ---- the family: an admin and three members, with made-up photos ----

    private async Task SetUpFamilyAsync(StorageCopy copy, CancellationToken token)
    {
        var accounts = await CheckAccounts.SetUpAsync(_anonymous, _member, ServerName, token);
        _admin = accounts.Admin;
        _anna = DevCredentials.Create("check-anna", CheckAccounts.MadeUpPassword());
        _ben = DevCredentials.Create("check-ben", CheckAccounts.MadeUpPassword());
        await CheckAccounts.AddMemberAsync(_anonymous, _admin, _anna, token);
        await CheckAccounts.AddMemberAsync(_anonymous, _admin, _ben, token);
        _run.Check(true, "The check's own server is set up: the admin check-admin and three members (the dev user, check-anna, check-ben), all made by invites (a small new library, nothing from .devdata)");

        _adminApi = new HttpClient { BaseAddress = _server };
        await DevApi.LoginAsync(_adminApi, _admin, token);

        var pictures = Directory.CreateDirectory(Path.Combine(copy.Folder, "pictures")).FullName;
        var ffmpeg = FfmpegTools.FindOnPath();

        using var memberHttp = new HttpClient { BaseAddress = _server };
        var memberApi = await DevApi.LoginAsync(memberHttp, _member, token);
        var taken = new DateTime(2026, 11, 14, 12, 0, 0, DateTimeKind.Utc);
        var index = 0;
        foreach (var name in new[] { "Mia-Birthday-Cake-01.jpg", "Mia-Birthday-Cake-02.jpg", "Mia-Birthday-Cake-03.jpg" })
        {
            await UploadAsync(memberHttp, ScreenFitLibrary.MakePicture(pictures, name, index++, 320, 240), taken.AddHours(index), token);
        }

        if (ffmpeg is not null)
        {
            var clip = Path.Combine(pictures, "Mia-Beach-Clip-01.mp4");
            await ffmpeg.MakeClipAsync(clip, 2, 320, 240, turnedBy90: false, token);
            await UploadAsync(memberHttp, clip, taken.AddHours(10), token);
        }
        else
        {
            _run.Note("FFmpeg is not on the PATH: no video is uploaded, so the Videos column is 0");
        }

        using var annaHttp = new HttpClient { BaseAddress = _server };
        await DevApi.LoginAsync(annaHttp, _anna, token);
        foreach (var name in new[] { "Anna-Secret-Diary-01.jpg", "Anna-Secret-Diary-02.jpg" })
        {
            await UploadAsync(annaHttp, ScreenFitLibrary.MakePicture(pictures, name, index++, 320, 240), taken.AddDays(1).AddHours(index), token);
        }

        // One of the member's photos goes to the trash (the trash column and "(1 in the trash)").
        var months = await memberApi.GetMonthsAsync(token);
        _firstMonth = months[0];
        var items = await memberApi.GetMonthAsync(_firstMonth, token);
        var photo = items.First(i => i.Type == "Photo");
        _firstAssetId = photo.Id;
        _firstSignedLink = photo.Urls.Original;
        await memberApi.MoveToTrashAsync(items.Last(i => i.Type == "Photo").Id, token);
        _run.Check(true, $"Made-up library: {_uploadedNames.Count} files uploaded over tus (the dev user {(ffmpeg is null ? "3 photos" : "3 photos and a clip")}, check-anna 2 photos), one of the dev user's photos is in the trash");
    }

    private async Task UploadAsync(HttpClient http, string file, DateTime taken, CancellationToken token)
    {
        await TusUpload.UploadAsync(http, file, taken, token);
        _uploadedNames.Add(Path.GetFileName(file));
        _bytesOf[Path.GetFileName(file)] = new FileInfo(file).Length;
    }

    // ---- small helpers shared by the desktop and phone runs ----

    private string Url(string path) => new Uri(_server, path.TrimStart('/')).AbsoluteUri;

    private async Task<List<AdminUserItem>> ApiUsersAsync() =>
        await _adminApi.GetFromJsonAsync<List<AdminUserItem>>("api/v1/admin/users") ?? [];

    private async Task<AdminUserItem> ApiUserAsync(string name) => (await ApiUsersAsync()).Single(u => u.UserName == name);

    private async Task<HttpResponseMessage> ApiAsync(HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await _adminApi.SendAsync(request);
    }

    /// <summary>Opens the app, logs in through the login page like a person, and waits for the top bar.</summary>
    private async Task LoginPageAsync(IPage page, DevCredentials who)
    {
        await page.GotoAsync(Url("/"));
        await page.WaitForURLAsync("**/login**", new PageWaitForURLOptions { Timeout = 30_000 });
        await page.GetByLabel("User name", new PageGetByLabelOptions { Exact = true }).FillAsync(who.UserName);
        await page.GetByLabel("Password", new PageGetByLabelOptions { Exact = true }).FillAsync(who.Password);
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Log in" }).ClickAsync();
        await page.GetByTestId("user-name").WaitForAsync(Opts);
    }

    private static Task<bool> NothingSticksOutAsync(IPage page) =>
        page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= document.documentElement.clientWidth");

    /// <summary>"12.0 GB", "5 MB", "320 KB", "0 B" (what the page shows) agrees with the real number of bytes, up to the rounding of its unit.</summary>
    private static bool SizeTextMatches(string text, long bytes)
    {
        text = text.Trim();
        if (bytes == 0)
        {
            return text == "0 B";
        }

        var match = Regex.Match(text, @"^([\d.]+) (KB|MB|GB)$");
        if (!match.Success)
        {
            return false;
        }

        var unit = match.Groups[2].Value switch { "KB" => 1024.0, "MB" => 1024.0 * 1024, _ => 1024.0 * 1024 * 1024 };
        var shown = double.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) * unit;
        return Math.Abs(shown - bytes) <= unit;
    }

    private long BytesOf(params string[] namePrefixes) =>
        _bytesOf.Where(pair => namePrefixes.Any(prefix => pair.Key.StartsWith(prefix, StringComparison.Ordinal))).Sum(pair => pair.Value);

    /// <summary>The row (desktop table) or card (phone) of one account.</summary>
    private static ILocator Item(IPage page, string name, bool phone) =>
        page.Locator(phone ? $"[data-testid=user-card][data-user='{name}']" : $"tr[data-testid=user-row][data-user='{name}']");

    private static async Task OpenMenuAsync(IPage page, string name, bool phone)
    {
        var item = Item(page, name, phone);
        var button = item.GetByTestId(phone ? "card-menu-button" : "table-menu-button");
        if (await button.GetAttributeAsync("aria-expanded") != "true")
        {
            await button.ClickAsync();
        }

        await item.GetByTestId("action-quota").WaitForAsync(Opts);
    }

    /// <summary>Opens the menu of an account and presses one of its actions. The question dialog opens.</summary>
    private static async Task StartActionAsync(IPage page, string name, string actionTestId, bool phone)
    {
        await OpenMenuAsync(page, name, phone);
        await Item(page, name, phone).GetByTestId(actionTestId).ClickAsync();
        await page.GetByTestId("confirm-dialog").WaitForAsync(Opts);
    }

    private static Task ConfirmAsync(IPage page) => page.GetByTestId("confirm-ok").ClickAsync();

    private static async Task WaitForDialogGoneAsync(IPage page) => await page.GetByTestId("confirm-dialog").WaitForAsync(Gone);


    /// <summary>Waits until an element's text (trimmed) is exactly <paramref name="text"/>. The "saved" notice appears BEFORE the page has read the list again, so a step that reads the row right after the notice can see the old text.</summary>
    private static Task WaitForTextAsync(ILocator element, string text) =>
        Assertions.Expect(element).ToHaveTextAsync(new System.Text.RegularExpressions.Regex($@"^\s*{System.Text.RegularExpressions.Regex.Escape(text)}\s*$"), new LocatorAssertionsToHaveTextOptions { Timeout = 30_000 });
    /// <summary>The text of an account's "limit" cell, read again until it agrees with <paramref name="bytes"/> (at most 30 s; then the last text).</summary>
    private static async Task<string> WaitForRowQuotaAsync(IPage page, string name, long? bytes)
    {
        var cell = Item(page, name, false).GetByTestId("row-quota");
        var giveUpAt = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            var text = (await cell.InnerTextAsync()).Trim();
            if ((bytes is { } b && SizeTextMatches(text, b)) || DateTime.UtcNow >= giveUpAt)
            {
                return text;
            }

            await page.WaitForTimeoutAsync(200);
        }
    }

    private static async Task<string> NoticeAsync(IPage page)
    {
        var notice = page.GetByTestId("users-notice");
        await notice.WaitForAsync(Opts);
        return (await notice.InnerTextAsync()).Trim();
    }
}
