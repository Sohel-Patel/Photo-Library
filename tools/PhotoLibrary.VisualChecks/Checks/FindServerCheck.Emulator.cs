using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.VisualChecks.Accounts;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Part C of check 4.9 (task 4.9d): the app on the EMULATOR refuses every wrong server. REFUSALS ONLY. The emulator cannot hear the home network, so the Debug
/// app reads made-up announcements from a file (<c>DebugAnnouncementFile</c>); all the rules and the proof stay switched on. A successful change
/// cannot be shown here: the emulator reaches this PC through its own small network, so the real server sees another address than the app called, and the
/// proof is rightly wrong.
/// <para>
/// Setup: a small new server (temp folder prefix <c>4.9-</c>, never <c>.devdata</c>) that the app reaches over <c>adb reverse</c> and a
/// <see cref="LinkProxy"/>; cutting that link (open connections too) is "the server does not answer". The fakes (<see cref="PretendFoundServer"/>) listen on this PC, where the emulator finds them at 10.0.2.2, an address on
/// its own Wi-Fi. In every step the saved address must stay, and the fakes may get only the proof question.
/// </para>
/// </summary>
public sealed partial class FindServerCheck
{
    private const string PretendFile = "files/pretend-announcements.json";

    private static readonly IPAddress Host = IPAddress.Parse(Emulator.HostAddress);

    /// <summary>The app's log line of one search, for example "Server search: not found, 3 refused (3 wrong network)".</summary>
    public static IReadOnlyList<string> SearchLines(string logcat) =>
        [.. logcat.Split('\n').Select(line => line.IndexOf("Server search:", StringComparison.Ordinal) is var at and >= 0 ? line[at..].Trim() : "").Where(line => line.Length > 0)];

    /// <summary>What must never be in such a line: an address, an id, a name. Only small numbers and fixed words are allowed.</summary>
    public static bool IsCleanSearchLine(string line) => Regex.IsMatch(line, @"^Server search: [a-z ,()0-9]+$") && !Regex.IsMatch(line, @"\d{3,}");

    /// <summary>The value of a saved text setting of the app (Android's shared_prefs XML), or null.</summary>
    public static string? SavedText(string xml, string name)
    {
        var match = Regex.Match(xml, $"<string name=\"{Regex.Escape(name)}\">([^<]*)</string>");
        return match.Success ? WebUtility.HtmlDecode(match.Groups[1].Value) : null;
    }

    private static async Task PartCAsync(CheckRun run, CancellationToken token)
    {
        if (!DevCredentials.TryRead(DevCredentials.ReadFromEnvironment, out var credentials, out var error))
        {
            throw new VisualCheckException(error);
        }

        var adb = await Adb.ConnectAsync(Environment.GetEnvironmentVariable("ANDROID_HOME"), run.Device, token);
        if (!Emulator.IsEmulator(adb.Serial))
        {
            throw new VisualCheckException("Part C runs on the emulator only (--device emulator-5554): it needs the emulator's own network.");
        }

        StorageCopy.DeleteLeftovers(StorageCopy.DefaultParent);
        await PhoneAppCheck.WakeAndCheckUnlockedAsync(run, adb, token);
        await using var part = new EmulatorPart(run, adb, credentials!, token);
        await part.RunAsync();
    }

    private sealed class EmulatorPart(CheckRun run, Adb adb, DevCredentials credentials, CancellationToken token) : IAsyncDisposable
    {
        private const string FirstName = "Find check server";
        private const string OtherName = "Other PC";

        private readonly string _repoRoot = TempServer.FindRepoRoot(AppContext.BaseDirectory);
        private readonly PhoneApp _app = new(adb);
        private readonly PhoneDriver _d = new(run, adb, new PhoneApp(adb), credentials, token);
        private readonly List<PretendFoundServer> _fakes = [];
        private readonly List<string> _allLines = [];
        private CopyServer? _server;
        private CopyServer? _other;
        private LinkProxy? _link;
        private int _phonePort;
        private Guid _serverId;
        private string _savedAddress = "";
        private string _serverKey = "";
        private bool _installed;

        private IPage Page => _d.Page;

        public async Task RunAsync()
        {
            (_server, _serverId, _serverKey) = await StartServerAsync(FirstName);
            _link = new LinkProxy(LinkProxy.FindFreePort()) { Target = _server.Address.Port };
            _link.Start();
            _phonePort = _link.Port;
            _savedAddress = $"http://127.0.0.1:{_phonePort}/";
            await _d.LinkAsync(_phonePort, _phonePort);

            var (installed, tail) = await PhoneApp.InstallAsync(_repoRoot, adb, token);
            run.Check(installed, "The app builds and installs on the emulator");
            if (!installed)
            {
                run.Note(tail);
                return;
            }

            _installed = true;
            await WriteAnnouncementsAsync(); // none: from now on the app never listens to a real network
            try
            {
                await FlowAsync();
            }
            catch (Exception ex) when (ex is VisualCheckException or PlaywrightException or TimeoutException)
            {
                run.Check(false, $"The check could not go on: {ex.Message.Split('\n')[0]}");
                if (_d.HasPage)
                {
                    await _d.ShotAsync("C-stopped");
                }
            }
        }

        private async Task FlowAsync()
        {
            // ---- C1 log in: the app saves the server's public key ----
            await _d.StopAndClearAsync();
            await _d.StartAppAsync();
            await _d.WaitAsync("connect-title");
            await _d.TypeAsync("[data-testid=server-address]", $"127.0.0.1:{_phonePort}");
            await _d.TapAsync("[data-testid=connect-button]");
            await _d.WaitAsync("server-name");
            await _d.LogInAsync();
            run.Check(await _d.WaitAsync("tab-photos", 30), "C1 the member connects and logs in");
            await _d.CloseOtherWindowAsync("C1");
            run.Check(await WaitAsync(async () => await SavedAsync("server.key") == _serverKey, 40), "C1 the app saved the server's public key, read from the saved address");
            await _d.OpenTabAsync("settings");

            // ---- C2 the server does not answer, and nothing is announced ----
            _link!.Cut();
            var line = await SearchAsync("not found");
            run.Check(line == "Server search: not found", $"C2 nothing announced: \"{line}\"");
            run.Check(await ChipAsync() == "off", "C2 the chip says \"Server is off\", no other message");
            await AssertUnchangedAsync("C2");

            // ---- C3 addresses that are not on this Wi-Fi ----
            var fake = NewFake();
            await _d.LinkAsync(fake.Port, fake.Port); // so a request to 127.0.0.1 on the phone WOULD reach the fake
            line = await SearchAsync(
                "3 wrong network", Announce("192.168.77.5", fake.Port), Announce("203.0.113.9", fake.Port), Announce("127.0.0.1", fake.Port));
            run.Check(line is not null && fake.Requests.Count == 0, $"C3 another network, a public address, this phone itself: not asked at all (\"{line}\")");
            await _d.UnlinkAsync(fake.Port);
            await AssertUnchangedAsync("C3");

            // ---- C4 another server's id ----
            line = await SearchAsync("1 other server", Announce(Emulator.HostAddress, fake.Port, id: Guid.NewGuid().ToString("N")));
            run.Check(line is not null && fake.Requests.Count == 0, $"C4 another server's id: not asked at all (\"{line}\")");
            await AssertUnchangedAsync("C4");

            // ---- C5 broken announcements ----
            line = await SearchAsync(
                "7 broken",
                Announce(Emulator.HostAddress, 0),
                Announce(Emulator.HostAddress, 70000),
                Announce(Emulator.HostAddress, fake.Port, id: "1234"),
                Announce(Emulator.HostAddress, fake.Port, id: _serverId.ToString("D")),
                Announce(Emulator.HostAddress, fake.Port, name: "Printer"),
                Announce(Emulator.HostAddress, fake.Port, name: "PhotoLibrary-" + new string('x', 80)),
                Announce("not an address", fake.Port));
            run.Check(line is not null && fake.Requests.Count == 0, $"C5 broken announcements: not asked at all (\"{line}\")");
            await AssertUnchangedAsync("C5");

            // ---- C6 a flood of copied ids ----
            var many = Enumerable.Range(0, 10).Select(_ => NewFake()).ToList();
            line = await SearchAsync("too many", [.. Enumerable.Range(0, 400).Select(i => Announce(Emulator.HostAddress, many[i % many.Count].Port))]);
            var asked = many.Count(server => server.Requests.Count > 0);
            run.Check(line is not null && asked == 5, $"C6 400 announcements with the copied id: {asked} of them got the question (5 is the limit; \"{line}\")");
            await AssertUnchangedAsync("C6");

            // ---- C7 the copied id, and another PhotoLibrary server at the saved address: search first, then the Connect screen ----
            (_other, _, _) = await StartServerAsync(OtherName);
            await WriteAnnouncementsAsync();
            await adb.RunAsync(["logcat", "-c"], token);
            var logBefore = _other.ReadLog(); // what the check itself asked while it set the server up
            LinkTo(_other);
            await _d.TapAsync("[data-testid=server-chip]");

            // Not a fixed time: what counts is that a search ended BEFORE the Connect screen came (gate 4.9f found an app that did not search).
            var connect = await _d.WaitAsync("connect-notice", 30);
            var searches = SearchLines(await LogAsync());
            run.Check(connect && searches.Count > 0, $"C7 another server at the saved address: the app looked for its own one first; when the Connect screen came, a search had ended (\"{string.Join(" | ", searches)}\")");
            var notice = connect ? await _d.TextAsync("connect-notice") : "";
            run.Check(connect && notice.Contains("not the one you logged in to", StringComparison.Ordinal), $"C7 nothing found: then the Connect screen says it (\"{notice}\")");
            var got = CopyServer.LinesAfter(logBefore, _other.ReadLog()).Where(entry => entry.Contains("HTTP ", StringComparison.Ordinal) && entry.Contains(" responded ", StringComparison.Ordinal)).ToList();
            run.Check(got.Count > 0 && got.All(entry => entry.Contains("HTTP GET /api/v1/server/info ", StringComparison.Ordinal)),
                $"C7 the other server got {got.Count} requests, every one only \"who are you?\" (server/info): nothing that needs a login");
            await _d.ShotAsync("C7-connect-screen");
            LinkTo(_server!);
            await _d.TapAsync("[data-testid=connect-cancel]");
            run.Check(await WaitAsync(async () => await ChipAsync() == "on", 40), "C7 our server is back: \"Server is on\", still logged in");
            await AssertUnchangedAsync("C7");

            // ---- C8 our id, but another key ----
            using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var stranger = NewFake(otherKey);
            await _d.OpenTabAsync("settings");
            _link!.Cut();
            line = await SearchAsync("another key", Announce(Emulator.HostAddress, stranger.Port));
            run.Check(line is not null && stranger.Requests.Count >= 1, $"C8 our id with another key: asked and refused (\"{line}\")");
            var box = await _d.WaitAsync("key-changed-box", 10);
            var words = box ? await _d.TextAsync("key-changed-text") : "";
            run.Check(words.StartsWith("Your server's security key has changed. The app did not connect to it by itself.", StringComparison.Ordinal), $"C8 the message is there: \"{words}\"");
            run.Check(box && !words.Any(char.IsDigit), "C8 the message does not show the found address");
            await _d.ShotAsync("C8-key-changed-settings");
            await _d.OpenTabAsync("photos");
            run.Check(await _d.WaitAsync("key-changed-box", 5), "C8 it is on the Photos tab too");
            await _d.ShotAsync("C8-key-changed-photos");
            await AssertUnchangedAsync("C8");

            // The searches have ended: "check now" asks the saved address, but no found one.
            var before = stranger.Requests.Count;
            await adb.RunAsync(["logcat", "-c"], token);
            await _d.TapAsync("[data-testid=server-chip]");
            await Task.Delay(6000, token);
            run.Check(stranger.Requests.Count == before && SearchLines(await LogAsync()).Count == 0, "C8 after that the app does not search any more");

            // ---- C9 the member types the address ----
            await _d.TapAsync("[data-testid=key-changed-type]");
            run.Check(await _d.WaitAsync("connect-title"), "C9 \"Type the address\" opens the Connect screen");
            LinkTo(_server!);
            await _d.TypeAsync("[data-testid=server-address]", $"127.0.0.1:{_phonePort}");
            await _d.TapAsync("[data-testid=connect-button]");
            run.Check(await _d.WaitAsync("connect-note", 15) && (await _d.TextAsync("connect-note")).Contains("still logged in", StringComparison.Ordinal), "C9 the same server: still logged in");
            await _d.TapAsync("[data-testid=connect-continue]");
            run.Check(await _d.WaitAsync("tab-photos", 15) && await WaitAsync(async () => await SavedAsync("server.key") == _serverKey, 40), "C9 the app read the server's key again");
            run.Check(!await _d.ExistsAsync("key-changed-box") && await WaitAsync(async () => await ChipAsync() == "on", 40), "C9 the message is gone, \"Server is on\"");
            await _d.ShotAsync("C9-connected-again");

            // ---- the end: what every fake got ----
            var requests = _fakes.SelectMany(server => server.Requests).ToList();
            var problems = requests.Select(request => request.Problem()).Where(problem => problem is not null).Distinct().ToList();
            run.Check(requests.Count > 0 && problems.Count == 0,
                $"C10 the fakes got {requests.Count} requests, every one only the proof question: no login, no cookie, nothing else{(problems.Count == 0 ? "" : " (" + string.Join("; ", problems) + ")")}");
            run.Check(_allLines.Count > 0 && _allLines.All(IsCleanSearchLine), $"C10 the app's {_allLines.Count} log lines hold only words and small numbers: no address, id or name");
            run.Check(await Page.EvaluateAsync<bool>("() => { const e = document.getElementById('blazor-error-ui'); return !e || getComputedStyle(e).display === 'none'; }"), "C10 no Blazor error bar");
        }

        // ---------------------------------------------------------------- helpers

        /// <summary>From now on this server is the one at the saved address. The old connections end, so the app really talks to the new one.</summary>
        private void LinkTo(CopyServer server)
        {
            _link!.Cut();
            _link.Target = server.Address.Port;
            _link.Restore();
        }

        private async Task<(CopyServer Server, Guid Id, string Key)> StartServerAsync(string name)
        {
            var copy = StorageCopy.CreateEmpty(StorageCopy.DefaultParent, StorageCopy.PrefixOfCheck49);
            var server = await CopyServer.StartAsync(_repoRoot, copy, [], token);
            using var http = new HttpClient { BaseAddress = server.Address };
            await CheckAccounts.SetUpAsync(http, credentials, name, token);
            var info = await http.GetFromJsonAsync<ServerInfoResponse>("api/v1/server/info", token);
            await DevApi.LoginAsync(http, credentials, token);
            var key = await http.GetFromJsonAsync<ServerKeyResponse>("api/v1/server/key", token);
            return (server, info!.ServerId!.Value, Convert.ToBase64String(key!.PublicKey));
        }

        private PretendFoundServer NewFake(ECDsa? key = null)
        {
            var fake = new PretendFoundServer(Host, _serverId, key);
            _fakes.Add(fake);
            return fake;
        }

        private object Announce(string address, int port, string? id = null, string? name = null) => new
        {
            name = name ?? "PhotoLibrary-" + _serverId.ToString("N")[..8],
            address,
            port,
            text = new Dictionary<string, string> { ["id"] = id ?? _serverId.ToString("N") },
        };

        private async Task WriteAnnouncementsAsync(params object[] announcements)
        {
            // Through base64 and in pieces: no character for the phone's shell to act on, and no command line that is too long.
            var text = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(announcements)));
            await adb.RunAsync(["shell", $"run-as {PhoneApp.PackageId} sh -c 'mkdir -p files; rm -f files/pretend.b64'"], token);
            foreach (var piece in text.Chunk(6000))
            {
                await adb.RunAsync(["shell", $"run-as {PhoneApp.PackageId} sh -c 'printf %s {new string(piece)} >> files/pretend.b64'"], token);
            }

            await adb.RunAsync(["shell", $"run-as {PhoneApp.PackageId} sh -c 'base64 -d files/pretend.b64 > {PretendFile}; rm -f files/pretend.b64'"], token);
        }

        /// <summary>
        /// New announcements, a real tap on the chip ("check now"), and the app's log line that says <paramref name="expected"/>. A search that already ran
        /// with the old announcements may write its line first, so the check waits for the right one (45 s at most).
        /// </summary>
        private async Task<string?> SearchAsync(string expected, params object[] announcements)
        {
            await WriteAnnouncementsAsync(announcements);
            await adb.RunAsync(["logcat", "-c"], token);
            await _d.TapAsync("[data-testid=server-chip]");
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed < TimeSpan.FromSeconds(45))
            {
                var lines = SearchLines(await LogAsync());
                if (lines.FirstOrDefault(line => line.Contains(expected, StringComparison.Ordinal)) is { } found)
                {
                    _allLines.AddRange(lines);
                    return found;
                }

                await Task.Delay(500, token);
            }

            run.Note($"no search said \"{expected}\"; the app's log: {string.Join(" | ", SearchLines(await LogAsync()))}");
            return null;
        }

        private Task<string> LogAsync() => adb.RunAsync(["logcat", "-d", "-v", "brief", "-s", "PhotoLibrary:I"], token);

        private async Task<string?> SavedAsync(string name) =>
            SavedText(await adb.RunAsync(["shell", $"run-as {PhoneApp.PackageId} sh -c 'cat shared_prefs/*.xml'"], token), name);

        private async Task<string?> ChipAsync() =>
            await Page.EvaluateAsync<string?>("() => document.querySelector('[data-testid=server-chip]')?.dataset.status ?? null");

        private async Task AssertUnchangedAsync(string step)
        {
            var address = await SavedAsync("server.address");
            var key = await SavedAsync("server.key");
            var login = await Page.EvaluateAsync<bool>("() => document.querySelector('input[type=password]') !== null");
            run.Check(address == _savedAddress && key == _serverKey && !login, $"{step} the saved address and key are the same as before, no login is asked");
        }

        private async Task<bool> WaitAsync(Func<Task<bool>> condition, int seconds)
        {
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed < TimeSpan.FromSeconds(seconds))
            {
                if (await condition())
                {
                    return true;
                }

                await Task.Delay(500, token);
            }

            return false;
        }

        // Whatever happened: the emulator is clean again, and nothing of this check runs or lies around on this computer.
        public async ValueTask DisposeAsync()
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            if (_installed)
            {
                await TryAsync(async () =>
                {
                    await adb.RunAsync(["shell", $"run-as {PhoneApp.PackageId} sh -c 'rm -f {PretendFile} files/pretend.b64; true'"], limit.Token);
                    await _d.StopAndClearAsync();
                    run.Check(true, "The emulator's app is clean again: no saved server, no login, no pretend announcements");
                });
            }

            foreach (var port in _d.Links.ToList())
            {
                await TryAsync(() => _app.RemoveReverseAsync(port, limit.Token));
            }

            if (_link is { } link)
            {
                await TryAsync(async () => await link.DisposeAsync());
            }

            foreach (var fake in _fakes)
            {
                await TryAsync(async () => await fake.DisposeAsync());
            }

            foreach (var server in new[] { _server, _other }.OfType<CopyServer>())
            {
                await TryAsync(async () => await server.DisposeAsync());
                run.Check(server.ProcessGone && server.FolderDeleted, "A server of this check is stopped and its folder is deleted");
            }
        }

        private async Task TryAsync(Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (Exception ex) when (ex is VisualCheckException or PlaywrightException or IOException or OperationCanceledException or InvalidOperationException or TimeoutException)
            {
                run.Check(false, $"clean-up step failed: {ex.Message.Split('\n')[0]}");
            }
        }
    }
}
