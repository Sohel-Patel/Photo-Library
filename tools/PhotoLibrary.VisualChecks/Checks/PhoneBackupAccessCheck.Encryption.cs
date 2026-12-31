using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.VisualChecks.Accounts;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Check 5.4 <b>Part A</b> (task 5.4d): the move of a family phone from plain HTTP to HTTPS, on the EMULATOR. It lives in this class because it needs the
/// same phone, the same Release screen reading and the same clean-up as check 3.8.
/// <para>
/// The emulator reaches this PC at 10.0.2.2. The plain port goes through a <see cref="LinkProxy"/> that writes down every plain request ("the network
/// recording"); the encrypted port goes straight to the check's own server. So one plain request too many after the move is seen. The go-between is a
/// program on this PC, so the server is told to treat its requests as the home network (<c>PretendConnectionsAreFromTheNetwork</c>, Debug only).
/// </para>
/// <list type="number">
/// <item>H1 to H8, once with the REAL app 0.4.1 and once with the REAL app 0.5.0 (the files of the GitHub releases): log in, back up, update the server
/// (the old app is refused with "Update the app" and keeps its login), install the new app over it while the server has no HTTPS, then with HTTPS:
/// move, restart, a copied library, a copy without its key file.</item>
/// <item>H9 to H12 with the Debug app, which can be given made-up announcements: a typed address, a download (H12, task 5.4f), the server at another
/// address, a fake server.</item>
/// </list>
/// The server "of today" for the old app is this server with <c>HttpsPort 0</c> and without the pretend setting: the old app sees what it saw before.
/// </summary>
public sealed partial class PhoneBackupAccessCheck
{
    /// <summary>Folders with the release files of 0.4.1 and 0.5.0, relative to the repository. Each holds the signed APK and its SHA256SUMS.txt.</summary>
    public static readonly IReadOnlyList<(string Version, string Folder)> OldReleases =
        [("0.4.1", ".local/release-download-0.4.1"), ("0.5.0", ".local/release-0.5.0/download")];

    private const string SignedApk = "com.suhel.photos-Signed.apk";
    private const string OnlyPlainQuestion = "GET /api/v1/server/info HTTP/1.1";

    private bool _encryption;
    private int _httpPort;
    private int _httpsPort;
    private readonly List<StorageCopy> _encryptionCopies = [];

    /// <summary>Runs check 5.4 Part A.</summary>
    public static Task RunEncryptionAsync(CheckRun run, CancellationToken cancellationToken) =>
        Emulator.IsEmulator(run.Device ?? "")
            ? new PhoneBackupAccessCheck { _encryption = true }.RunAsync(run, null, cancellationToken)
            : throw new VisualCheckException("Check 5.4 Part A runs on the emulator only (--device emulator-5554): it installs old Release apps and needs the emulator's own network.");

    /// <summary>What is wrong with a recording after the move: every plain request that is not the bare question "who are you?".</summary>
    public static IReadOnlyList<string> ForbiddenPlainRequests(IEnumerable<PlainRequest> recording) =>
        [.. recording.Where(request => request.HasLogin || request.Line != OnlyPlainQuestion).Select(request => request.Line + (request.HasLogin ? " +login" : ""))];

    private string PhoneAddress => $"{Emulator.HostAddress}:{_proxy!.Port}";

    private async Task PrepareEncryptionServerAsync()
    {
        _httpPort = PublishedServer.FindFreePort();
        _httpsPort = PublishedServer.FindFreePort();
        _proxy = new LinkProxy(LinkProxy.FindFreePort()) { Target = _httpPort };
        _proxy.Start();
        await NewEncryptionLibraryAsync();
    }

    /// <summary>A new empty library with an old server (no HTTPS) and the two accounts.</summary>
    private async Task NewEncryptionLibraryAsync()
    {
        _copy = StorageCopy.CreateEmpty(StorageCopy.DefaultParent, StorageCopy.PrefixOfCheck54);
        _encryptionCopies.Add(_copy);
        _server = await StartServerAsync(https: false, fromTheNetwork: false); // the accounts are made on the server PC
        using var http = new HttpClient { BaseAddress = _server.Address };
        await CheckAccounts.SetUpAsync(http, _credentials, ServerName, _token);
    }

    /// <param name="fromTheNetwork">The go-between counts as the home network: plain HTTP gets only what an updated server still answers there.</param>
    private Task<CopyServer> StartServerAsync(bool https, bool fromTheNetwork = true, params string[] more) =>
        CopyServer.StartAsync(
            _repoRoot, _copy!,
            [
                "--HttpsPort", https ? _httpsPort.ToString(CultureInfo.InvariantCulture) : "0",
                "--PretendConnectionsAreFromTheNetwork", fromTheNetwork ? "true" : "false",
                .. more,
            ],
            _token, port: _httpPort);

    private async Task StopServerAsync()
    {
        _serverStops.Stopped(DateTime.UtcNow);
        await _server!.StopKeepingCopyAsync();
        _stoppedServers.Add(_server);
    }

    private async Task RestartServerAsync(bool https, bool fromTheNetwork = true)
    {
        await StopServerAsync();
        _server = await StartServerAsync(https, fromTheNetwork);
        _serverStops.BackAgain(DateTime.UtcNow);
    }

    private List<string> AllLines() => [.. _stoppedServers.SelectMany(server => server.ReadLog()), .. _server!.ReadLog()];

    private int CountRequests(string method, string path) => BackupCheckRules.Requests(AllLines()).Count(request => request.Method == method && request.Path == path);

    private async Task EncryptionStepsAsync()
    {
        var only = Environment.GetEnvironmentVariable("PL_CHECK_54_STEPS"); // "0.4.1", "0.5.0" or "debug": runs only that (a slice)
        foreach (var (version, folder) in OldReleases)
        {
            if (only is null || only == version)
            {
                await StepGuardAsync($"app {version}", () => UpdatedPhoneStepsAsync(version, Path.Combine(_repoRoot, folder, SignedApk)));
            }
        }

        if (only is null || only == "debug")
        {
            await StepGuardAsync("Debug app", DebugAppStepsAsync);
        }

        if (only is not null)
        {
            _run.Note($"NOT a full run: only \"{only}\" (PL_CHECK_54_STEPS)");
        }
    }

    private async Task StepGuardAsync(string name, Func<Task> step)
    {
        try
        {
            await step();
        }
        catch (Exception ex) when (ex is VisualCheckException or Microsoft.Playwright.PlaywrightException or TimeoutException or HttpRequestException)
        {
            _run.Check(false, $"{name}: the steps could not go on: {ex.Message.Split('\n')[0]}");
            await SaveScreenAsync($"{name}-stopped");
        }
    }

    // =====================================================================================================================
    // H1 to H8: a real old app, then the new Release app over it
    // =====================================================================================================================

    private async Task UpdatedPhoneStepsAsync(string version, string oldApk)
    {
        var run = _run;
        run.Note($"---- the real app {version}, then the new app over it ----");
        if (!File.Exists(oldApk))
        {
            throw new VisualCheckException($"The app {version} is not in {oldApk}. Download it from the GitHub release first.");
        }

        var newApk = await BuildNewReleaseAppAsync();
        await RestartServerWithNewLibraryAsync();
        await RestartServerAsync(https: false, fromTheNetwork: false); // the server of today

        // ---- H1 the family phone of today ----
        await _d.CloseViewAsync();
        await _app.StopAsync(_token);
        await _app.UninstallIfInstalledAsync(_token);
        await _adb.RunAsync(["install", oldApk], _token);
        await GivePermissionsAsync();
        await _app.OpenFromLauncherAsync(_token);
        await WaitProcessAsync();
        await LogInByScreenAsync();
        var first = await PushToCameraAsync($"PL54-{version}-1.jpg", 701);
        await BackUpByScreenAsync();
        await WaitForServerAsync($"H1 {version}", first);
        var installed = await _adb.RunAsync(["shell", "dumpsys", "package", PhoneApp.PackageId], _token);
        run.Check(installed.Contains($"versionName={version[..3]}", StringComparison.Ordinal), $"H1 {version}: the old app is logged in and has a backup list");
        var logins = CountRequests("POST", "/api/v1/auth/login");

        // ---- H2 the server is updated first: the old app is refused, with words, and keeps its login ----
        await RestartServerAsync(https: true);
        await _app.StopAsync(_token);
        await _app.OpenFromLauncherAsync(_token);
        await WaitProcessAsync();
        run.Check(await WaitScreenNodeAsync(n => n.Text.Contains("Update the app", StringComparison.Ordinal), 60) is not null, $"H2 {version}: the old app with the updated server says \"Update the app\" ({await ScreenWordsAsync()})");
        await SaveScreenAsync($"H2-{version}-update-the-app");
        var second = await PushToCameraAsync($"PL54-{version}-2.jpg", 702);
        await TapWordsAsync("Backup");
        if (await FindInViewAsync(n => n.HasPlace && n.Text == "Backup now" && n.Enabled, 20) is { } backupNow)
        {
            await TapAtAsync(backupNow);
        }

        await Task.Delay(TimeSpan.FromSeconds(20), _token);
        run.Note($"H2 {version}: the Backup tab of the old app says: {await ScreenWordsAsync()}");
        await SaveScreenAsync($"H2-{version}-backup-tab");
        run.Check(!ServerFingerprints().Contains(second.Sha) && CountRequests("POST", "/api/v1/uploads") == 1, $"H2 {version}: nothing is sent: photo 2 waits on the phone");
        run.Check(!await ScreenHasAsync(n => n.IsField && n.Password), $"H2 {version}: no login page: the login is kept");

        // ---- H3 the new app over the old one, with a server whose HTTPS cannot run ----
        await RestartServerAsync(https: false);
        await _app.StopAsync(_token);
        await _adb.RunAsync(["install", "-r", newApk], _token);
        await _adb.RunAsync(["logcat", "-c"], _token);
        _proxy!.ClearRecording();
        await _app.OpenFromLauncherAsync(_token);
        await WaitProcessAsync();
        run.Check(await WaitScreenNodeAsync(Words("Photos"), 40) is not null, $"H3 {version}: the new app over it opens Photos, no login");
        run.Check(await WaitScreenNodeAsync(n => n.Text.Contains("accepts only encrypted connections", StringComparison.Ordinal), 60) is not null, $"H3 {version}: Photos says why nothing loads ({await ScreenWordsAsync()})");
        await SaveScreenAsync($"H3-{version}-photos");
        await OpenSettingsByScreenAsync();
        run.Check(await FindInViewAsync(n => n.Text == "Connection: not encrypted yet", 30) is not null, $"H3 {version}: Settings says \"Connection: not encrypted yet\"");
        await SaveScreenAsync($"H3-{version}-not-encrypted-yet");
        var plain = ForbiddenPlainRequests(_proxy.Recording);
        run.Check(plain.Count == 0, $"H3 {version}: the new app sent nothing private over plain HTTP, only \"who are you?\"{(plain.Count == 0 ? "" : ": " + string.Join(" | ", plain.Take(5)))}");

        // ---- H4 the server is updated: the phone moves by itself ----
        await RestartServerAsync(https: true);
        await OpenAppAgainAsync();
        run.Check(await UntilAsync(async () => (await MoveLinesAsync()).Contains("Encrypted connection: on"), TimeSpan.FromSeconds(60)), $"H4 {version}: the app moved by itself");
        _proxy!.ClearRecording();
        await OpenSettingsByScreenAsync();
        run.Check(await FindInViewAsync(n => n.Text == "Connection: encrypted", 30) is not null, $"H4 {version}: Settings says \"Connection: encrypted\"");
        await SaveScreenAsync($"H4-{version}-encrypted");
        var third = await PushToCameraAsync($"PL54-{version}-3.jpg", 703);
        await BackUpByScreenAsync();
        await WaitForServerAsync($"H4 {version} (over HTTPS)", third);
        AssertNoPlainRequest($"H4 {version}");
        await WaitForServerAsync($"H4 {version} (the photo that waited since H2)", second);

        // ---- H5 the app is killed and started again ----
        await _app.StopAsync(_token);
        await _app.OpenFromLauncherAsync(_token);
        await WaitProcessAsync();
        run.Check(await WaitScreenNodeAsync(n => n.Text == "Server is on", 60) is not null, $"H5 {version}: started again: \"Server is on\", no login");
        run.Check(CountRequests("POST", "/api/v1/auth/login") == logins, $"H5 {version}: nobody logged in again since the old app did");
        run.Check(CountRequests("POST", "/api/v1/uploads") == 3, $"H5 {version}: 3 photos, {CountRequests("POST", "/api/v1/uploads")} uploads: nothing was sent twice");
        AssertNoPlainRequest($"H5 {version}");

        // ---- H6 HTTPS does not answer any more: no way back ----
        await RestartServerAsync(https: false);
        await OpenAppAgainAsync();
        run.Check(await WaitScreenNodeAsync(n => n.Text.StartsWith("Server is off", StringComparison.Ordinal), 60) is not null, $"H6 {version}: a server without HTTPS: \"Server is off\", although its plain port answers");
        await SaveScreenAsync($"H6-{version}-off");
        AssertNoPlainRequest($"H6 {version}");

        // ---- H7 the whole library copied to another folder ----
        await StopServerAsync();
        var original = _copy!;
        var copied = StorageCopy.CreateEmpty(StorageCopy.DefaultParent, StorageCopy.PrefixOfCheck54);
        _encryptionCopies.Add(copied);
        CopyFolder(original.StorageRoot, copied.StorageRoot);
        _copy = copied;
        _server = await StartServerAsync(https: true);
        await OpenAppAgainAsync();
        run.Check(await WaitScreenNodeAsync(n => n.Text == "Server is on", 60) is not null, $"H7 {version}: the library copied to another folder: the phone connects by itself, no login");
        await BackUpByScreenAsync();
        await Task.Delay(TimeSpan.FromSeconds(15), _token);
        run.Check(CountRequests("POST", "/api/v1/uploads") == 3 && CountRequests("POST", "/api/v1/auth/login") == logins, $"H7 {version}: nothing is sent twice, nobody logs in");
        AssertNoPlainRequest($"H7 {version}");

        // ---- H8 the same copy without the key file ----
        await StopServerAsync();
        var key = Path.Combine(copied.StorageRoot, "data", "server-identity.key");
        var keptKey = await File.ReadAllBytesAsync(key, _token);
        File.Delete(key);
        _server = await StartServerAsync(https: true); // makes a new key
        var before = _server.ReadLog();
        await OpenAppAgainAsync();
        await Task.Delay(TimeSpan.FromSeconds(20), _token);
        var got = BackupCheckRules.Requests(CopyServer.LinesAfter(before, _server.ReadLog()));
        run.Check(got.Count == 0, $"H8 {version}: the copy without its key file: the phone refuses it, the server got {got.Count} requests");
        run.Check(!await ScreenHasAsync(n => n.Text == "Server is on"), $"H8 {version}: the screen does not say that the server is on ({await ScreenWordsAsync()})");
        await SaveScreenAsync($"H8-{version}-other-key");
        AssertNoPlainRequest($"H8 {version}");

        // The key file is copied back (the rule of the README): everything works again.
        await StopServerAsync();
        await File.WriteAllBytesAsync(key, keptKey, _token);
        _server = await StartServerAsync(https: true);
        await _app.StopAsync(_token);
        await _app.OpenFromLauncherAsync(_token);
        await WaitProcessAsync();
        run.Check(await WaitScreenNodeAsync(n => n.Text == "Server is on", 60) is not null, $"H8 {version}: with the key file back the phone connects again, no login");
        AssertNoPlainRequest($"H8 {version} (key back)");
    }

    // =====================================================================================================================
    // H9 to H11: the Debug app
    // =====================================================================================================================

    private async Task DebugAppStepsAsync()
    {
        var run = _run;
        run.Note("---- the Debug app: a typed address, another address, a fake server ----");
        await RestartServerWithNewLibraryAsync();
        await RestartServerAsync(https: true);
        if (!await FreshInstallAsync("for the steps with made-up announcements"))
        {
            return;
        }

        await PretendAsync();
        _proxy!.ClearRecording();
        await LogInAsync(PhoneAddress);
        run.Check(_proxy.Recording.Count > 0 && ForbiddenPlainRequests(_proxy.Recording).Count == 0, "H9 a typed plain address: only \"who are you?\" went over HTTP; the password went over HTTPS");
        await _d.OpenTabAsync("settings");
        run.Check(await _d.TextAsync("home-connection") == "Connection: encrypted", "H9 Settings says \"Connection: encrypted\"");
        run.Check(await _d.ExistsAsync("home-connection-note"), "H9 and that nobody checked the key of a typed address");
        await _d.ShotAsync("H9-typed-address");
        _proxy.ClearRecording();
        await DownloadOverHttpsAsync();

        // ---- H10 the server at another place, announced with its id ----
        var serverId = (await InfoAsync()).ServerId!.Value;
        var oldHttps = _httpsPort;
        var logins = CountRequests("POST", "/api/v1/auth/login");
        await StopServerAsync();
        _httpPort = PublishedServer.FindFreePort();
        _httpsPort = PublishedServer.FindFreePort();
        _server = await StartServerAsync(https: true);
        await PretendAsync(Announcement(serverId, _httpPort, _httpsPort));
        await _d.TapAsync("[data-testid=server-chip]");
        run.Check(await UntilAsync(async () => await SavedAddressAsync() == $"https://{Emulator.HostAddress}:{_httpsPort}/", TimeSpan.FromSeconds(60)), "H10 the server moved to another port: the app found it by its key");
        run.Check(await UntilAsync(async () => await HomeChipAsync() == "on", TimeSpan.FromSeconds(30)) && CountRequests("POST", "/api/v1/auth/login") == logins, "H10 \"Server is on\", still logged in");
        run.Check(_proxy.Recording.Count == 0, $"H10 {_proxy.Recording.Count} plain requests");
        await _d.ShotAsync("H10-found");

        // ---- H11 a fake server with the right id and another key ----
        var real = _copy!;
        var realHttps = _httpsPort;
        await StopServerAsync();
        var fakeLibrary = StorageCopy.CreateEmpty(StorageCopy.DefaultParent, StorageCopy.PrefixOfCheck54);
        _encryptionCopies.Add(fakeLibrary);
        CopyFolder(real.StorageRoot, fakeLibrary.StorageRoot);
        File.Delete(Path.Combine(fakeLibrary.StorageRoot, "data", "server-identity.key"));
        _copy = fakeLibrary;
        _httpPort = PublishedServer.FindFreePort();
        _httpsPort = PublishedServer.FindFreePort();
        _server = await StartServerAsync(https: true);
        var before = _server.ReadLog();
        await PretendAsync(Announcement(serverId, _httpPort, _httpsPort));
        await _d.TapAsync("[data-testid=server-chip]");
        var box = await _d.WaitAsync("key-changed-box", 60);
        run.Check(box && BackupCheckRules.Requests(CopyServer.LinesAfter(before, _server.ReadLog())).Count == 0, "H11 a fake with the right id and another key: the message shows, and the fake got no request at all");
        run.Check(await SavedAddressAsync() == $"https://{Emulator.HostAddress}:{realHttps}/", "H11 the saved address did not change");
        await _d.ShotAsync("H11-key-changed");

        // The real server is back while the fake's announcement is still there.
        await StopServerAsync();
        _copy = real;
        _httpsPort = PublishedServer.FindFreePort();
        _server = await StartServerAsync(https: true);
        await PretendAsync(Announcement(serverId, _httpPort, _httpsPort));
        await _d.TapAsync("[data-testid=server-chip]");
        run.Check(await UntilAsync(async () => await HomeChipAsync() == "on", TimeSpan.FromSeconds(75)) && !await _d.ExistsAsync("key-changed-box"), "H11 the real server is back at another port: found by its key, and the message is gone");
        run.Check(_proxy.Recording.Count == 0 && oldHttps != _httpsPort, $"H11 {_proxy.Recording.Count} plain requests from the first login on");

        await PairByQrCodeAsync();
        await StoppedDownloadsAsync();
    }

    /// <summary>
    /// H14 (task 5.4f): a download that is cut, and one whose app is killed. Neither leaves a half file. Over plain HTTP with an old server, because only
    /// this check's go-between can make the link slow and cut it.
    /// </summary>
    private async Task StoppedDownloadsAsync()
    {
        var run = _run;
        await RestartServerWithNewLibraryAsync();
        await RestartServerAsync(https: false, fromTheNetwork: false);
        if (!await FreshInstallAsync("for the stopped downloads"))
        {
            return;
        }

        // A real picture with 6 MB behind its end: big enough to be stopped in the middle.
        var name = $"PL54-stopped-{DateTime.UtcNow:HHmmss}.jpg";
        var picture = MakePictureWithPlace(name, 755);
        await using (var file = File.Open(picture, FileMode.Append))
        {
            await file.WriteAsync(System.Security.Cryptography.RandomNumberGenerator.GetBytes(6 * 1024 * 1024), _token);
        }

        var (http, _) = await PcApiForTabAsync();
        using (http)
        {
            await TusUpload.UploadAsync(http, picture, new DateTime(2024, 6, 1, 12, 0, 0, DateTimeKind.Utc), _token);
        }

        _cameraFiles.Add($"/sdcard/Download/{name}"); // when a step fails

        // The Debug app uses plain HTTP only to "this phone itself": the go-between is reached over the cable.
        await _d.LinkAsync(_proxy!.Port, _proxy.Port);
        await LogInAsync($"127.0.0.1:{_proxy.Port}");
        run.Check(await OpenFirstPhotoAsync(), "H14 the photo opens");

        try
        {
            // The link breaks in the middle.
            _proxy!.ResponseDelayMs = 400; // at most 64 KB each time: about 40 seconds for this file
            await _d.TapAsync("[data-testid=viewer-download]");
            run.Check(await UntilAsync(async () => (await HalfFilesAsync(name)).Length > 0, TimeSpan.FromSeconds(20)), $"H14 a half file is there while the download runs (\"{await _d.TextAsync("download-message")}\")");
            await _d.ShotAsync("H14-saving");

            // The photo is closed and another tab is open: the message stays, so the person knows that the app must stay open.
            await _app.PressBackAsync(_token);
            await _d.OpenTabAsync("settings");
            var elsewhere = await _d.TextAsync("download-message");
            run.Check(
                elsewhere.StartsWith($"Saving {name}", StringComparison.Ordinal) && !await _d.ExistsAsync("viewer") && !await _d.ExistsAsync("download-message-close"),
                $"H14 the photo is closed, on the Settings tab the message is still there: \"{elsewhere}\"");
            await _d.ShotAsync("H14-saving-on-settings");
            _proxy.Cut();
            run.Check(
                await _d.WaitConditionAsync("document.querySelector('[data-testid=download-message]')?.innerText === 'The download stopped before the end. Nothing was saved. Try again.'", TimeSpan.FromSeconds(90)),
                $"H14 the link breaks: \"{await _d.TextAsync("download-message")}\"");
            run.Check(await FilesInDownloadsAsync(name) == "", "H14 and no file is left, not even a half one");
            await _d.ShotAsync("H14-stopped");
            await _d.TapAsync("[data-testid=download-message-close]");
            run.Check(await UntilAsync(async () => !await _d.ExistsAsync("download-message"), TimeSpan.FromSeconds(5)), "H14 a tap on its cross closes the message");

            // The app is killed in the middle.
            _proxy.ResponseDelayMs = 0;
            _proxy.Restore();
            run.Check(await UntilAsync(async () => await HomeChipAsync() == "on", TimeSpan.FromSeconds(60)), "H14 the server is back");
            run.Check(await OpenFirstPhotoAsync(), "H14 the photo opens again");
            _proxy.ResponseDelayMs = 400;
            await _d.TapAsync("[data-testid=viewer-download]");
            var halfAgain = await UntilAsync(async () => (await HalfFilesAsync(name)).Length > 0, TimeSpan.FromSeconds(40));
            await _d.CloseViewAsync();
            await _app.StopAsync(_token);
            run.Check(halfAgain && (await HalfFilesAsync(name)).Length > 0, "H14 the app is killed in the middle: its half file is still there, hidden");
        }
        finally
        {
            _proxy!.ResponseDelayMs = 0;
            _proxy.Restore();
        }

        await _d.StartAppAsync();
        run.Check(await UntilAsync(async () => await FilesInDownloadsAsync(name) == "", TimeSpan.FromSeconds(20)), "H14 the next app start removes it");
    }

    private async Task<bool> OpenFirstPhotoAsync()
    {
        await _d.OpenTabAsync("photos");
        if (!await _d.WaitConditionAsync("document.querySelector('[data-testid=timeline] [data-asset]') !== null", TimeSpan.FromSeconds(30)))
        {
            return false;
        }

        await _d.TapAsync("[data-testid=timeline] [data-asset]");
        return await _d.WaitAsync("viewer-download");
    }

    /// <summary>Every file in Downloads with this name in it, also the hidden half ones (".pending-...").</summary>
    private async Task<string> FilesInDownloadsAsync(string name) =>
        (await _adb.RunAsync(["shell", $"ls -a /sdcard/Download | grep {Path.GetFileNameWithoutExtension(name)} || true"], _token)).Trim();

    private async Task<string> HalfFilesAsync(string name) =>
        await FilesInDownloadsAsync(name) is var files && files.StartsWith(".pending-", StringComparison.Ordinal) ? files : "";

    /// <summary>H13 (task 5.4e): a new phone scans the QR code of an encrypted server. The scan file takes the place of the camera.</summary>
    private async Task PairByQrCodeAsync()
    {
        var run = _run;
        await StopServerAsync();
        _proxy!.Target = _httpPort;
        _server = await StartServerAsync(https: true, fromTheNetwork: true, "--PairingAddresses:0", $"http://{PhoneAddress}");
        if (!await FreshInstallAsync("for the QR code"))
        {
            return;
        }

        await _d.StartAppAsync();
        run.Check(await _d.WaitAsync("scan-button"), "H13 a new phone starts on the Connect page");
        await PretendAsync();
        using var api = new PairingApi(_server.Address, _credentials);
        var link = (await api.MakeCodeAsync(_token)).PairingLink;
        run.Check(link.Contains(".photolibrary.invalid", StringComparison.Ordinal), "H13 the QR code holds the server's key");
        var before = _server.ReadLog();
        _proxy.ClearRecording();

        // The same code with the key of somebody else.
        var at = link.IndexOf("k-", StringComparison.Ordinal) + 2;
        await _app.WriteScanFileAsync(link[..at] + (link[at] == 'b' ? 'c' : 'b') + link[(at + 1)..], _token);
        await _d.TapAsync("[data-testid=scan-button]");
        run.Check(await _d.WaitAsync("scan-error", 40), $"H13 another key in the QR code: refused (\"{await _d.TextAsync("scan-error")}\")");
        await _d.ShotAsync("H13-wrong-key");
        var got = BackupCheckRules.Requests(CopyServer.LinesAfter(before, _server.ReadLog()));
        run.Check(got.Count == 0 && _proxy.Recording.Count == 0, $"H13 and the server got {got.Count} requests, {_proxy.Recording.Count} of them plain");

        await _app.WriteScanFileAsync(link, _token);
        await _d.TapAsync("[data-testid=scan-button]");
        run.Check(await _d.WaitAsync("tab-settings", 60), "H13 the right QR code logs the phone in");
        await _d.OpenTabAsync("settings");
        run.Check(
            await _d.TextAsync("home-connection") == "Connection: encrypted" && !await _d.ExistsAsync("home-connection-note"),
            "H13 Settings says \"Connection: encrypted\", without the note about a key that nobody checked");
        run.Check(_proxy.Recording.Count == 0, $"H13 {_proxy.Recording.Count} plain requests, not even \"who are you?\"");
        await _d.ShotAsync("H13-paired");
    }

    /// <summary>H12 (task 5.4f): Download goes over the encrypted connection, byte for byte, and a second one gets a number.</summary>
    private async Task DownloadOverHttpsAsync()
    {
        var name = $"PL54-download-{DateTime.UtcNow:HHmmss}";
        var original = Describe(MakePictureWithPlace(name + ".jpg", 754), hasPlace: true, isVideo: false);
        var (http, _) = await PcApiForTabAsync();
        using (http)
        {
            await TusUpload.UploadAsync(http, original.LocalPath, new DateTime(2024, 6, 1, 12, 0, 0, DateTimeKind.Utc), _token);
        }

        _run.Check(await OpenFirstPhotoAsync(), "H12 the photo opens over HTTPS");
        foreach (var expected in new[] { $"{name}.jpg", $"{name} (1).jpg" })
        {
            _cameraFiles.Add($"'/sdcard/Download/{expected}'"); // with quotes for the shell of the phone; deleted at the end
            await _d.TapAsync("[data-testid=viewer-download]");
            var said = await _d.WaitConditionAsync(
                $"document.querySelector('[data-testid=download-message]')?.innerText === 'Saved {expected} in Downloads.'", TimeSpan.FromSeconds(30));
            var hash = await _adb.RunAsync(["shell", $"sha256sum '/sdcard/Download/{expected}'"], _token);
            _run.Check(said && hash.StartsWith(original.Sha, StringComparison.OrdinalIgnoreCase), $"H12 Download: \"{await _d.TextAsync("download-message")}\", and the file is the original, byte for byte");
        }

        await _d.ShotAsync("H12-downloaded");
        _run.Check(_proxy!.Recording.Count == 0, $"H12 {_proxy.Recording.Count} plain requests for the photo and its downloads");
        await _app.PressBackAsync(_token);
        await _d.OpenTabAsync("settings");
    }

    // =====================================================================================================================
    // helpers
    // =====================================================================================================================

    private async Task RestartServerWithNewLibraryAsync()
    {
        await StopServerAsync();
        _proxy!.Target = _httpPort;
        _stoppedServers.Clear(); // their logs belong to the steps before; each was checked when it stopped
        await NewEncryptionLibraryAsync();
        _proxy.ClearRecording();
    }

    private string? _newApk;

    private async Task<string> BuildNewReleaseAppAsync()
    {
        if (_newApk is not null)
        {
            return _newApk;
        }

        foreach (var name in new[] { "PL_ANDROID_KEYSTORE", "PL_ANDROID_KEYSTORE_PASSWORD" })
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name)))
            {
                throw new VisualCheckException($"{name} is not set: Android installs the new app over the old one only when both have the release key.");
            }
        }

        var (ok, output) = await PhoneApp.RunDotnetAsync(_repoRoot, ["build", "src/PhotoLibrary.Mobile", "-c", "Release", "-p:AndroidPackageFormat=apk"], _token);
        var apk = Path.Combine(_repoRoot, "src", "PhotoLibrary.Mobile", "bin", "Release", "net10.0-android", SignedApk);
        _run.Check(ok && File.Exists(apk), "The new Release app is built and signed");
        return ok ? _newApk = apk : throw new VisualCheckException("The new app could not be built: " + output.TrimEnd().Split('\n')[^1]);
    }

    private async Task GivePermissionsAsync()
    {
        string[] permissions = _api >= 33
            ? ["READ_MEDIA_IMAGES", "READ_MEDIA_VIDEO", "ACCESS_MEDIA_LOCATION", "POST_NOTIFICATIONS"]
            : ["READ_EXTERNAL_STORAGE", "ACCESS_MEDIA_LOCATION"];
        foreach (var permission in permissions)
        {
            await _adb.RunAsync(["shell", "pm", "grant", PhoneApp.PackageId, "android.permission." + permission], _token);
        }
    }

    private async Task LogInByScreenAsync()
    {
        _run.Check(await WaitScreenNodeAsync(Words("Connect to your server"), 60) is not null, "The first start shows \"Connect to your server\"");
        await TypeIntoFieldAsync(0, PhoneAddress);
        await _adb.RunAsync(["shell", "input", "keyevent", "KEYCODE_ENTER"], _token);
        if (await WaitScreenNodeAsync(n => n.IsField && n.Password, 30) is null)
        {
            throw new VisualCheckException("The login page did not come: " + await ScreenWordsAsync());
        }

        await TypeIntoFieldAsync(0, _credentials.UserName);
        await TypeIntoFieldAsync(1, _credentials.Password);
        await _adb.RunAsync(["shell", "input", "keyevent", "KEYCODE_ENTER"], _token);
        if (await WaitScreenNodeAsync(Words("Backup"), 40) is null)
        {
            await _app.PressBackAsync(_token); // a "Save password?" sheet
            _ = await WaitScreenNodeAsync(Words("Backup"), 25) ?? throw new VisualCheckException("The app did not open after the login: " + await ScreenWordsAsync());
        }
    }

    /// <summary>A picture in the phone's CAMERA folder: every version backs that up without a question.</summary>
    private async Task<TestFile> PushToCameraAsync(string name, int seed)
    {
        var file = Describe(MakePictureWithPlace(name, seed), hasPlace: true, isVideo: false);
        await _adb.RunAsync(["shell", $"mkdir -p {ChoiceCameraFolder}"], _token);
        await _adb.RunAsync(["push", file.LocalPath, $"{ChoiceCameraFolder}/{name}"], _token);
        _cameraFiles.Add($"{ChoiceCameraFolder}/{name}");
        await TellAndroidAsync($"{ChoiceCameraFolder}/{name}", _token);
        await Task.Delay(1500, _token);
        return file;
    }

    private readonly List<string> _cameraFiles = [];

    private Task TellAndroidAsync(string path, CancellationToken token) =>
        _adb.RunAsync(["shell", "am", "broadcast", "-a", "android.intent.action.MEDIA_SCANNER_SCAN_FILE", "-d", $"file://{path}"], token);

    private async Task RemoveCameraFilesAsync(CancellationToken token)
    {
        foreach (var path in _cameraFiles)
        {
            await _adb.RunAsync(["shell", $"rm -f {path}"], token);
            await TellAndroidAsync(path, token);
        }
    }

    private async Task BackUpByScreenAsync()
    {
        await TapUntilAsync("Photos", n => n.Text == "Server is on", "54-photos"); // the Backup tab reads the phone's list when it opens
        await TapWordsAsync("Backup");
        var start = await FindInViewAsync(n => n.HasPlace && n.Text == "Backup now" && n.Enabled, 60)
            ?? throw new VisualCheckException("\"Backup now\" cannot be tapped: " + await ScreenWordsAsync());
        await TapAtAsync(start);
    }

    private async Task WaitForServerAsync(string label, TestFile file)
    {
        await UntilAsync(() => Task.FromResult(ServerFingerprints().Contains(file.Sha)), TimeSpan.FromSeconds(90));
        CheckServerHas(label, file);
        await Task.Delay(3000, _token); // the run ends
    }

    private async Task OpenSettingsByScreenAsync() => await TapUntilAsync("Settings", n => n.Text.StartsWith("Connection: ", StringComparison.Ordinal), "54-settings");

    /// <summary>Home and back: the app looks at the server again at once.</summary>
    private async Task OpenAppAgainAsync()
    {
        await _app.PressHomeAsync(_token);
        await Task.Delay(1500, _token);
        await _app.OpenFromLauncherAsync(_token);
        await Task.Delay(2500, _token);
    }

    private async Task<string> MoveLinesAsync() => await _adb.RunAsync(["logcat", "-d", "-v", "brief", "-s", "PhotoLibrary:I"], _token);

    private void AssertNoPlainRequest(string label)
    {
        var recording = _proxy!.Recording;
        _run.Check(recording.Count == 0, $"{label}: {recording.Count} plain requests since the move{(recording.Count == 0 ? "" : ": " + string.Join(" | ", recording.Take(5)))}");
    }

    private async Task<ServerInfoResponse> InfoAsync()
    {
        using var http = new HttpClient { BaseAddress = _server!.Address };
        return (await http.GetFromJsonAsync<ServerInfoResponse>("api/v1/server/info", _token))!;
    }

    private async Task<string?> SavedAddressAsync() => FindServerCheck.SavedText(await SavedSettingsAsync(), "server.address");

    private static object Announcement(Guid serverId, int port, int tls) => new
    {
        name = "PhotoLibrary-" + serverId.ToString("N")[..8],
        address = Emulator.HostAddress,
        port,
        text = new Dictionary<string, string> { ["id"] = serverId.ToString("N"), ["tls"] = tls.ToString(CultureInfo.InvariantCulture) },
    };

    private async Task PretendAsync(params object[] announcements)
    {
        var text = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(announcements)));
        await _adb.RunAsync(["shell", $"run-as {PhoneApp.PackageId} sh -c 'mkdir -p files; printf %s {text} | base64 -d > files/pretend-announcements.json'"], _token);
    }

    private static void CopyFolder(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }
}
