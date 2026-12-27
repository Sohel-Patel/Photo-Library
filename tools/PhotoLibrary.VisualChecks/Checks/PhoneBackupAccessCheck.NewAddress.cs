using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Playwright;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.VisualChecks.Accounts;
using PhotoLibrary.VisualChecks.Phone;
using PhotoLibrary.VisualChecks.Windows;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Check 4.9 <b>Part B</b> (task 4.9f): a REAL phone on the REAL home Wi-Fi finds its server again by itself. It lives in this class because it needs the
/// same phone, the same real backup and the same clean-up as check 3.8.
/// <para>
/// The check's own small server (temp folder prefix <c>3.8-</c>, never <c>.devdata</c>) listens on the home network on port 5080 or 5081 (the two test ports with a
/// firewall rule) and announces itself with real mDNS. Only with <c>PL_CHECK_49_OWNER_PRESENT=1</c>: Windows asks for Administrator ONCE (see
/// <see cref="AddressChanger"/>), for the firewall rule that the installer would make and for this PC's other address.
/// </para>
/// <list type="number">
/// <item>B1 log in over the Wi-Fi; the app saves the server's key.</item>
/// <item>B2 the server moves to another port in the middle of a backup: found with no tap, the upload goes on, nothing is sent twice.</item>
/// <item>B3 the server moves while the app is closed: "Server is on" at most 30 s after the app is opened.</item>
/// <item>B4 THIS PC gets another IP address, and later its old one again in the middle of a backup: found both times.</item>
/// <item>B5 battery: no search and no MulticastLock while the server is on; one search a minute while it is off; none after the Home key.</item>
/// <item>B6 five fakes on the real network: another id, the copied id without a proof, an old proof, a passed-on proof, another key. Each gets only the
/// proof question, and the saved address never changes.</item>
/// </list>
/// </summary>
public sealed partial class PhoneBackupAccessCheck
{
    public const string AddressOwnerPresentVariable = "PL_CHECK_49_OWNER_PRESENT";

    private const int FirstHomePort = 5080;
    private const int SecondHomePort = 5081;
    private const int RelayedPort = 5091; // the real server while a fake passes the question on to it; the phone never hears of it

    /// <summary>Long enough over a fast Wi-Fi that the server can move in the middle.</summary>
    private const int MovingBackupMegabytes = 400;

    private static readonly TimeSpan FoundAfterOpening = TimeSpan.FromSeconds(30);

    private bool _newAddress;
    private string? _homeAddress; // what the member types: "192.168.1.5:5080"
    private string _pcAddress = "";
    private Guid _homeServerId;
    private string _homeKey = "";
    private int _loginsAtTheStart;

    /// <summary>Runs Part B of check 4.9 on the phone.</summary>
    public static Task RunNewAddressAsync(CheckRun run, CancellationToken cancellationToken) =>
        Environment.GetEnvironmentVariable(AddressOwnerPresentVariable) == "1"
            ? new PhoneBackupAccessCheck { _newAddress = true }.RunAsync(run, null, cancellationToken)
            : throw new VisualCheckException($"Part B changes this PC's IP address for a few minutes and asks for Administrator: set {AddressOwnerPresentVariable}=1 when the owner is at the PC.");

    // =====================================================================================================================
    // what the check reads
    // =====================================================================================================================

    /// <summary>
    /// The requests a server got from the first one of a phone on. True when the phone's first request is the proof question. The check itself asks a new
    /// server "are you up?" (<c>GET server/info</c>) at most once with an answer, before any phone can know it.
    /// </summary>
    public static bool StartsWithTheProof(IReadOnlyList<LoggedRequest> requests, int ownQuestions)
    {
        var first = requests.TakeWhile(request => request.Path != "/api/v1/server/prove").ToList();
        return first.Count < requests.Count
            && first.Count <= ownQuestions
            && first.All(request => request is { Method: "GET", Path: "/api/v1/server/info" });
    }

    private List<string> HomeLog() => [.. _stoppedServers.SelectMany(server => server.ReadLog()), .. _server!.ReadLog()];

    private int LoginsSoFar() => BackupCheckRules.Count(BackupCheckRules.Requests(HomeLog()), "POST", "/api/v1/auth/login");

    private int UploadsStarted() => BackupCheckRules.Requests(HomeLog()).Count(request => request is { Method: "POST", Path: "/api/v1/uploads" });

    private Task<string> SavedSettingsAsync() => _adb.RunAsync(["shell", $"run-as {PhoneApp.PackageId} sh -c 'cat shared_prefs/*.xml'"], _token);

    private static bool KeyChangedIsSaved(string xml) => xml.Contains("name=\"server.key-changed\" value=\"true\"", StringComparison.Ordinal);

    private Task<string?> HomeChipAsync() =>
        _d.Page.EvaluateAsync<string?>("() => document.querySelector('[data-testid=server-chip]')?.dataset.status ?? null");

    private async Task<bool> UntilAsync(Func<Task<bool>> condition, TimeSpan limit)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < limit)
        {
            if (await condition())
            {
                return true;
            }

            await Task.Delay(300, _token);
        }

        return false;
    }

    private async Task<IReadOnlyList<string>> SearchLinesAsync() =>
        FindServerCheck.SearchLines(await _adb.RunAsync(["logcat", "-d", "-v", "brief", "-s", "PhotoLibrary:I"], _token));

    // =====================================================================================================================
    // the server on the home network
    // =====================================================================================================================

    private async Task PrepareHomeServerAsync()
    {
        if (_isEmulator)
        {
            throw new VisualCheckException("Part B needs a real phone on the home Wi-Fi (the emulator has a pretend network).");
        }

        var phoneAddress = await _app.WifiAddressAsync(_token) ?? throw new VisualCheckException("The phone is not on the Wi-Fi.");
        _pcAddress = PcAddressOnTheNetworkOf(phoneAddress, PcAddresses())
            ?? throw new VisualCheckException($"This computer is not on the phone's network (phone {phoneAddress}).");
        _homeAddress = $"{_pcAddress}:{FirstHomePort}";
        _run.Note($"phone {phoneAddress}, this computer {_pcAddress}");
        _copy = StorageCopy.CreateEmpty(StorageCopy.DefaultParent, StorageCopy.PrefixOfCheck38);
    }

    private Task<CopyServer> StartHomeServerAsync(int port, bool announce = true) =>
        CopyServer.StartAsync(_repoRoot, _copy!, ["--ListenOnNetwork", "true", "--AnnounceOnNetwork", announce ? "true" : "false"], _token, port: port);

    /// <summary>The server is off, like after a power cut: no goodbye.</summary>
    private async Task HomeServerOffAsync()
    {
        _serverStops.Stopped(DateTime.UtcNow);
        await _server!.StopKeepingCopyAsync();
        if (!_stoppedServers.Contains(_server))
        {
            _stoppedServers.Add(_server);
        }
    }

    private async Task HomeServerOnAsync(int port, bool announce = true)
    {
        _server = await StartHomeServerAsync(port, announce);
        if (port == _phoneLooksAtPort)
        {
            _serverStops.BackAgain(DateTime.UtcNow);
        }
    }

    // The check stopped the server on purpose: from then until it answers again where the phone looks for it (the old place, or the new place that
    // the phone has found). The change of this PC's address in B4 is not such a stop.
    private readonly ServerStops _serverStops = new();
    private int _phoneLooksAtPort = FirstHomePort;

    // =====================================================================================================================
    // the steps
    // =====================================================================================================================

    private async Task NewAddressStepsAsync()
    {
        await using var changer = await AddressChanger.StartAsync(_run, _repoRoot, _pcAddress, _token);
        _run.Check(true, $"The firewall rule for the check's server is there (UDP 5353, Private, local subnet); a free address was found ({changer.TestAddress})");

        // After the rule, so Windows has no reason to ask about the firewall.
        await HomeServerOnAsync(FirstHomePort);
        using (var http = new HttpClient { BaseAddress = _server!.Address })
        {
            await CheckAccounts.SetUpAsync(http, _credentials, ServerName, _token);
            _homeServerId = (await http.GetFromJsonAsync<ServerInfoResponse>("api/v1/server/info", _token))!.ServerId!.Value;
            await DevApi.LoginAsync(http, _credentials, _token);
            _homeKey = Convert.ToBase64String((await http.GetFromJsonAsync<ServerKeyResponse>("api/v1/server/key", _token))!.PublicKey);
        }

        _run.Note("---- B1. Log in over the real Wi-Fi ----");
        if (!await PrepareBackupAsync())
        {
            return;
        }

        await _d.ReconnectViewAsync();
        _run.Check(await UntilAsync(async () => FindServerCheck.SavedText(await SavedSettingsAsync(), "server.key") == _homeKey, TimeSpan.FromSeconds(40)),
            $"B1. The app is logged in at {_homeAddress} and saved the server's public key");
        _loginsAtTheStart = LoginsSoFar();

        byte[]? oldProof = null;
        var oldRandom = RandomNumberGenerator.GetBytes(ServerProof.RandomBytes);
        foreach (var (name, step) in new (string, Func<Task>)[]
        {
            ("B2", async () => oldProof = await StepMoveDuringABackupAsync(oldRandom)),
            ("B3", StepMoveWhileTheAppIsClosedAsync),
            ("B4", () => StepRealAddressChangeAsync(changer)),
            ("B5", StepBatteryAsync),
            ("B6", () => StepFakesAsync(oldRandom, oldProof)),
        })
        {
            try
            {
                await step();
            }
            catch (Exception ex) when (ex is VisualCheckException or PlaywrightException or TimeoutException or HttpRequestException or System.Net.Sockets.SocketException)
            {
                _run.Check(false, $"{name}. The step could not go on: {ex.Message.Split('\n')[0]}");
                await SaveScreenAsync($"{name}-stopped");
            }
        }

        _run.Check(LoginsSoFar() == _loginsAtTheStart, $"In the whole part nobody had to log in again ({LoginsSoFar() - _loginsAtTheStart} more logins)");
    }

    /// <summary>The phone has the new address, the server is on, and the login, the key and the page are as before.</summary>
    private async Task<bool> CheckFoundAsync(string label, string address, TimeSpan limit, Stopwatch clock)
    {
        var expected = $"http://{address}/";
        var found = await UntilAsync(async () => FindServerCheck.SavedText(await SavedSettingsAsync(), "server.address") == expected, limit - clock.Elapsed);
        var on = await UntilAsync(async () => await HomeChipAsync() == "on", TimeSpan.FromSeconds(10));
        var seconds = clock.Elapsed.TotalSeconds;
        if (found && on)
        {
            _phoneLooksAtPort = new Uri(expected).Port;
            _serverStops.BackAgain(DateTime.UtcNow);
        }

        _run.Check(found && on && clock.Elapsed <= limit, $"{label} The phone found the server at {address} by itself, no tap: \"Server is on\" after {seconds:0.0} s (limit {limit.TotalSeconds:0} s)");
        var saved = await SavedSettingsAsync();
        var loginAsked = await _d.Page.EvaluateAsync<bool>("() => document.querySelector('input[type=password], [data-testid=connect-title]') !== null");
        _run.Check(FindServerCheck.SavedText(saved, "server.key") == _homeKey && !KeyChangedIsSaved(saved) && !loginAsked && !await _d.ExistsAsync("key-changed-box"),
            $"{label} Still logged in, the same key, no question and no message");
        _run.Note($"{label} the app's log: {string.Join(" | ", await SearchLinesAsync())}");
        return found && on;
    }

    private void CheckProofCameFirst(string label, IEnumerable<string> log, int ownQuestions)
    {
        var requests = BackupCheckRules.Requests(log);
        _run.Check(StartsWithTheProof(requests, ownQuestions),
            $"{label} At the new address the server got the proof question first, before anything else (its log: {string.Join(", ", requests.Take(4).Select(request => $"{request.Method} {request.Path}"))} ...)");
    }

    private void CheckSentOnce(string label, TestFile file)
    {
        CheckServerHas(label, file);
        var summary = UploadLogReader.ForFile(HomeLog(), file.Size);
        _run.Check(summary.WentOnFromItsSavedPlace,
            $"{label} The upload went on from its saved place: {summary.Starts} start(s), taken up again at {string.Join(", ", summary.ResumeOffsets.Select(offset => offset.ToString("N0", CultureInfo.InvariantCulture)))}, {summary.RepeatedPieces} piece(s) sent twice");
        if (!summary.WentOnFromItsSavedPlace)
        {
            foreach (var line in UploadLogReader.ExplainFile(HomeLog(), file.Size))
            {
                _run.Note($"{label} server log: {line}");
            }
        }
    }

    /// <summary>The number "Backed up" on the Backup tab, and a second "Backup now" that sends nothing.</summary>
    private async Task CheckListStaysAsync(string label, int before)
    {
        await _d.OpenTabAsync("backup");
        await UntilAsync(async () => await CountOfAsync("backed-up") == before, TimeSpan.FromSeconds(20));
        var now = await CountOfAsync("backed-up");
        _run.Check(now == before && before > 0, $"{label} \"Backed up\" is the same as before ({before}, now {now})");
        var uploads = UploadsStarted();
        if (await StartBackupAsync(label))
        {
            await WaitEndedAsync(label, "Complete", 120);
            _run.Check(UploadsStarted() == uploads, $"{label} A second backup sends nothing again ({UploadsStarted() - uploads} uploads)");
        }

        await SaveScreenAsync($"{label.TrimEnd('.')}-backup-tab");
    }

    private async Task<int> BackedUpAsync()
    {
        await _d.OpenTabAsync("backup");
        await UntilAsync(async () => await CountOfAsync("backed-up") > 0, TimeSpan.FromSeconds(20));
        return await CountOfAsync("backed-up");
    }

    private async Task<TestFile?> StartBigBackupAsync(string label, string name, int seed)
    {
        var big = MakeBigPicture(name, seed, MovingBackupMegabytes);
        await PushAsync(big);
        if (!await StartBackupAsync(label))
        {
            return null;
        }

        var uploading = await WaitUploadingAsync(WholePieceMegabytes * Megabyte);
        _run.Check(uploading is not null, $"{label} The backup is uploading over the Wi-Fi ({uploading?.Sent / Megabyte} of {MovingBackupMegabytes} MB sent)");
        return uploading is null ? null : big;
    }

    // ---- B2 ----

    private async Task<byte[]?> StepMoveDuringABackupAsync(byte[] random)
    {
        _run.Note("---- B2. The server moves to another port in the middle of a backup ----");
        await _adb.RunAsync(["logcat", "-c"], _token);
        if (await StartBigBackupAsync("B2.", "PL49-move.jpg", 491) is not { } big)
        {
            return null;
        }

        await HomeServerOffAsync();
        await HomeServerOnAsync(SecondHomePort);
        var clock = Stopwatch.StartNew();
        await CheckFoundAsync("B2.", $"{_pcAddress}:{SecondHomePort}", TimeSpan.FromSeconds(90), clock);
        CheckProofCameFirst("B2.", _server!.ReadLog(), ownQuestions: 1);
        await WaitEndedAsync("B2.", "Complete");
        CheckSentOnce("B2.", big);
        await SaveScreenAsync("B2-found");

        // A real proof for exactly the address and port where a fake will stand later (B6): the old random number is all that is wrong with it.
        using var http = new HttpClient();
        using var answer = await http.PostAsJsonAsync($"http://{_pcAddress}:{SecondHomePort}/api/v1/server/prove", new ServerProofRequest { Random = random }, _token);
        return await answer.Content.ReadAsByteArrayAsync(_token);
    }

    // ---- B3 ----

    private async Task StepMoveWhileTheAppIsClosedAsync()
    {
        _run.Note("---- B3. The server moves while the app is closed ----");
        var before = await BackedUpAsync();
        await _d.CloseViewAsync();
        await _app.StopAsync(_token);
        await HomeServerOffAsync();
        await HomeServerOnAsync(FirstHomePort);
        await _adb.RunAsync(["logcat", "-c"], _token);
        var clock = Stopwatch.StartNew();
        await _d.StartAppAsync();
        await CheckFoundAsync("B3.", _homeAddress!, FoundAfterOpening, clock);
        CheckProofCameFirst("B3.", _server!.ReadLog(), ownQuestions: 1);
        await CheckListStaysAsync("B3.", before);
    }

    // ---- B4 ----

    private async Task StepRealAddressChangeAsync(AddressChanger changer)
    {
        _run.Note($"---- B4. This PC really gets another IP address: {_pcAddress} becomes {changer.TestAddress} ----");
        var before = await BackedUpAsync();
        await _d.CloseViewAsync();
        await _app.StopAsync(_token);
        var logBefore = _server!.ReadLog();
        await changer.ChangeAsync(_token);
        var announced = await UntilAsync(
            () => Task.FromResult(CopyServer.LinesAfter(logBefore, _server.ReadLog()).Any(line => line.Contains($"announced on the home network at {changer.TestAddress}", StringComparison.Ordinal))), TimeSpan.FromSeconds(60));
        _run.Check(announced && !PcAddresses().Contains(_pcAddress), $"B4. This PC is at {changer.TestAddress} now, not at {_pcAddress} any more, and the running server announces itself there");

        await _adb.RunAsync(["logcat", "-c"], _token);
        var clock = Stopwatch.StartNew();
        await _d.StartAppAsync();
        _run.Note($"B4. right after the start the chip says \"{await HomeChipAsync()}\"");
        await CheckFoundAsync("B4.", $"{changer.TestAddress}:{FirstHomePort}", FoundAfterOpening, clock);
        CheckProofCameFirst("B4.", CopyServer.LinesAfter(logBefore, _server.ReadLog()), ownQuestions: 0);
        await CheckListStaysAsync("B4.", before);

        _run.Note("---- B4b. The address comes from the router again, in the middle of a backup ----");
        await _adb.RunAsync(["logcat", "-c"], _token);
        var big = await StartBigBackupAsync("B4b.", "PL49-back.jpg", 492);
        clock.Restart();
        _pcAddress = await changer.PutBackAsync(_token);
        _homeAddress = $"{_pcAddress}:{FirstHomePort}";
        await CheckFoundAsync("B4b.", _homeAddress, TimeSpan.FromSeconds(150), clock);
        if (big is not null)
        {
            await WaitEndedAsync("B4b.", "Complete");
            CheckSentOnce("B4b.", big);
        }
    }

    // ---- B5 ----

    private async Task StepBatteryAsync()
    {
        _run.Note("---- B5. Battery ----");
        async Task<bool> LockHeldAsync() => BackupServiceProbe.MulticastLockHeld(await _adb.RunAsync(["shell", "dumpsys", "wifi"], _token));

        await _adb.RunAsync(["logcat", "-c"], _token);
        var held = 0;
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(65))
        {
            held += await LockHeldAsync() ? 1 : 0;
            await Task.Delay(3000, _token);
        }

        _run.Check((await SearchLinesAsync()).Count == 0 && held == 0, $"B5. Server on, app open for 65 s: no search, no MulticastLock ({(await SearchLinesAsync()).Count} searches, lock seen {held} times)");

        await _adb.RunAsync(["logcat", "-c"], _token);
        await HomeServerOffAsync();
        clock.Restart();
        held = 0;
        var ends = new List<TimeSpan>(); // when the check saw the line of each search
        while (clock.Elapsed < TimeSpan.FromSeconds(200) && ends.Count < 3)
        {
            held += await LockHeldAsync() ? 1 : 0;
            while (ends.Count < (await SearchLinesAsync()).Count)
            {
                ends.Add(clock.Elapsed);
            }

            await Task.Delay(1000, _token);
        }

        var gaps = ends.Zip(ends.Skip(1), (a, b) => (b - a).TotalSeconds).ToList();
        _run.Check(ends.Count == 3 && gaps.All(gap => gap is > 55 and < 70), $"B5. Server off: one search a minute ({string.Join(" s, ", gaps.Select(gap => gap.ToString("0", CultureInfo.InvariantCulture)))} s apart)");
        _run.Check(held > 0, $"B5. While it listens it holds the MulticastLock (seen {held} times), so the check above can really see one");

        await _app.PressHomeAsync(_token);
        await Task.Delay(TimeSpan.FromSeconds(3), _token);
        await _adb.RunAsync(["logcat", "-c"], _token);
        clock.Restart();
        held = 0;
        while (clock.Elapsed < TimeSpan.FromSeconds(75))
        {
            held += await LockHeldAsync() ? 1 : 0;
            await Task.Delay(3000, _token);
        }

        _run.Check((await SearchLinesAsync()).Count == 0 && held == 0, $"B5. After the Home key: no search for 75 s, no MulticastLock ({(await SearchLinesAsync()).Count} searches, lock seen {held} times)");
        await HomeServerOnAsync(FirstHomePort);
        await _app.OpenFromLauncherAsync(_token);
        await Task.Delay(1500, _token);
        await _d.ReconnectViewAsync();
        _run.Check(await UntilAsync(async () => await HomeChipAsync() == "on", TimeSpan.FromSeconds(40)), "B5. App opened again, server on again: \"Server is on\"");
    }

    // ---- B6 ----

    private async Task StepFakesAsync(byte[] oldRandom, byte[]? oldProof)
    {
        _run.Note("---- B6. Five fakes on the real network ----");
        var here = IPAddress.Parse(_pcAddress);
        var fakes = new List<PretendFoundServer>();
        var lines = new List<string>();
        var saved = $"http://{_homeAddress}/";

        async Task<PretendFoundServer> OneAsync(int number, string what, string expected, Guid id, Func<PretendFoundServer> make, bool changesTheNote, int port = SecondHomePort)
        {
            await using var fake = make();
            fakes.Add(fake);
            await using var announcer = new PretendAnnouncer(here, $"PhotoLibrary-fake{number}", id, port);
            await _adb.RunAsync(["logcat", "-c"], _token);
            await _d.TapAsync("[data-testid=server-chip]"); // "check now"
            string? line = null;
            await UntilAsync(async () => (line = (await SearchLinesAsync()).FirstOrDefault(text => text.Contains(expected, StringComparison.Ordinal))) is not null, TimeSpan.FromSeconds(80));
            lines.AddRange(await SearchLinesAsync());
            var settings = await SavedSettingsAsync();
            var asked = fake.Requests.Count;
            _run.Check(line is not null && (expected.Contains("other server", StringComparison.Ordinal) ? asked == 0 : asked > 0),
                $"B6.{number} {what}: refused after {asked} proof question(s) (\"{line ?? string.Join(" | ", await SearchLinesAsync())}\")");
            _run.Check(FindServerCheck.SavedText(settings, "server.address") == saved && FindServerCheck.SavedText(settings, "server.key") == _homeKey && KeyChangedIsSaved(settings) == changesTheNote,
                $"B6.{number} The saved address and key are the same as before");
            return fake;
        }

        // A wrong signature leaves the note "the key changed". The real server at the saved address takes it back at the next app start.
        async Task RealServerAgainAsync(string label)
        {
            await HomeServerOnAsync(FirstHomePort);
            await _d.RestartAppAsync();
            _run.Check(await UntilAsync(async () => await HomeChipAsync() == "on" && !KeyChangedIsSaved(await SavedSettingsAsync()), TimeSpan.FromSeconds(60)),
                $"{label} The real server is back at the saved address: \"Server is on\", the note about the key is gone");
        }

        await _d.OpenTabAsync("settings");
        await HomeServerOffAsync();
        await OneAsync(1, "Another server's id", "1 other server", Guid.NewGuid(), () => new PretendFoundServer(here, _homeServerId, homePort: SecondHomePort), changesTheNote: false);
        await OneAsync(2, "The copied id, no proof", "1 no proof", _homeServerId, () => new PretendFoundServer(here, _homeServerId, homePort: SecondHomePort), changesTheNote: false);

        // The old proof is a right one, for this very address: only its random number is old.
        var old = oldProof is null ? null : JsonSerializer.Deserialize<ServerProofResponse>(oldProof, JsonSerializerOptions.Web);
        using (var key = ECDsa.Create())
        {
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(_homeKey), out _);
            _run.Check(old is not null && key.VerifyData(ServerProof.BuildMessage(oldRandom, _homeServerId, here, SecondHomePort, old.StartNumber), old.Signature, HashAlgorithmName.SHA256),
                "B6.3 The recorded proof was really a right one for this address, port and server");
        }

        await OneAsync(3, "An old proof played back", "another key", _homeServerId, () => new PretendFoundServer(here, _homeServerId, answer: _ => Task.FromResult(oldProof), homePort: SecondHomePort), changesTheNote: true);
        await RealServerAgainAsync("B6.3");

        // The real server runs, but not at the saved place; the fake asks IT for the proof.
        await _d.OpenTabAsync("settings");
        await HomeServerOffAsync();
        await HomeServerOnAsync(RelayedPort, announce: false);
        var relayed = 0;
        using (var http = new HttpClient())
        {
            async Task<byte[]?> PassOnAsync(string question)
            {
                using var body = new StringContent(question, System.Text.Encoding.UTF8, "application/json");
                using var answer = await http.PostAsync($"http://{_pcAddress}:{RelayedPort}/api/v1/server/prove", body, _token);
                relayed += answer.IsSuccessStatusCode ? 1 : 0;
                return answer.IsSuccessStatusCode ? await answer.Content.ReadAsByteArrayAsync(_token) : null;
            }

            await OneAsync(4, "The question passed on to the real server", "another key", _homeServerId, () => new PretendFoundServer(here, _homeServerId, answer: PassOnAsync, homePort: SecondHomePort), changesTheNote: true);
        }

        _run.Check(relayed > 0, $"B6.4 The real server really signed the passed-on question ({relayed} times), for its own port, not for the fake's");
        await HomeServerOffAsync();
        await RealServerAgainAsync("B6.4");

        await _d.OpenTabAsync("settings");
        await HomeServerOffAsync();
        using (var stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256))
        {
            await OneAsync(5, "The copied id and another key", "another key", _homeServerId, () => new PretendFoundServer(here, _homeServerId, stranger, homePort: SecondHomePort), changesTheNote: true);
        }

        var box = await _d.WaitAsync("key-changed-box", 10);
        var words = box ? await _d.TextAsync("key-changed-text") : "";
        _run.Check(words.StartsWith("Your server's security key has changed. The app did not connect to it by itself.", StringComparison.Ordinal) && !words.Any(char.IsDigit),
            $"B6.5 The message is there, without the found address: \"{words}\"");
        await _d.ShotAsync("B6-key-changed");
        await RealServerAgainAsync("B6.5");

        var requests = fakes.SelectMany(fake => fake.Requests).ToList();
        var problems = requests.Select(request => request.Problem()).Where(problem => problem is not null).Distinct().ToList();
        _run.Check(requests.Count >= 4 && problems.Count == 0,
            $"B6. The fakes got {requests.Count} requests, every one only the proof question: no login, no photo, nothing else{(problems.Count == 0 ? "" : " (" + string.Join("; ", problems) + ")")}");
        _run.Check(lines.Count > 0 && lines.All(FindServerCheck.IsCleanSearchLine), $"B6. The app's {lines.Count} log lines hold only words and small numbers: no address, id or name");
    }
}
