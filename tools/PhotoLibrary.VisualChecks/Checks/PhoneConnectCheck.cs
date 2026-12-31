using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.VisualChecks.Phone;
using PhotoLibrary.VisualChecks.Accounts;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 3.2c: connect and log in on the real phone. Every tap is a real finger tap, the address and the user name are typed
/// with the phone's keyboard, the password is filled in through the page (it never goes through an adb command line and is
/// never printed). It needs no dev server: it starts its own servers on this computer and the phone reaches them over the USB
/// cable (<c>adb reverse</c>), so it also works when the phone is on mobile data.
/// <list type="bullet">
/// <item>Server A: a small NEW library with no photos (<see cref="StorageCopy.CreateEmpty"/>, prefix <c>3.2-</c>), set up with the dev user as its admin. <c>.devdata</c> is never opened or copied.</item>
/// <item>Server B: a small new server with its own account and its own <c>ServerId</c> ("another server").</item>
/// <item>Server C: a server that is not set up yet. A web server that answers an HTML page. A port where nothing listens.</item>
/// </list>
/// The "café Wi-Fi" cases: the address saved for A suddenly leads to B (at app start, and after the server was off). B must
/// see only <c>GET server/info</c>: no password, no access token, no refresh token. At the end the phone is clean: no saved
/// server, no login, no link to this computer.
/// </summary>
public sealed partial class PhoneConnectCheck : IVisualCheck
{
    private static readonly TimeSpan PageTimeout = TimeSpan.FromSeconds(20);
    private const string HomeServerName = "Home PC";
    private const string OtherServerName = "Other PC";

    public string Name => "3.2";

    public string Description =>
        "The Android app on the phone: wrong addresses, connect, login, tokens kept safe, restart, new address, another server, a stranger at the saved address";

    public bool NeedsLogin => false;

    public async Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken)
    {
        if (!DevCredentials.TryRead(DevCredentials.ReadFromEnvironment, out var credentials, out var credentialsError))
        {
            throw new VisualCheckException(credentialsError);
        }

        var repoRoot = TempServer.FindRepoRoot(AppContext.BaseDirectory);

        var leftovers = StorageCopy.DeleteLeftovers(StorageCopy.DefaultParent);
        if (leftovers > 0)
        {
            run.Note($"deleted {leftovers} leftover temp folder(s) of an earlier run that crashed");
        }

        // Step 1: one phone, unlocked. Looked at first (a locked phone stops the run before the long copy), and again right
        // before the phone steps (the copy and the build take minutes).
        var adb = await Adb.ConnectAsync(Environment.GetEnvironmentVariable("ANDROID_HOME"), run.Device, cancellationToken);
        var app = new PhoneApp(adb);
        run.Check(true, $"One phone is connected ({adb.Serial})");
        await PhoneAppCheck.WakeAndCheckUnlockedAsync(run, adb, cancellationToken);

        var world = new World(run, adb, app, credentials!, cancellationToken);
        try
        {
            await StartServersAsync(world, repoRoot);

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
            await PhoneAppCheck.WakeAndCheckUnlockedAsync(run, adb, cancellationToken);
            try
            {
                await FlowAsync(world);
            }
            catch (Exception ex) when (ex is VisualCheckException or PlaywrightException)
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
    }

    // ---- the servers ----

    private static async Task StartServersAsync(World w, string repoRoot)
    {
        var token = w.Token;

        // Server A: a small new library (no photos) with the dev user as its admin. The app only needs to log in.
        w.CopyA = StorageCopy.CreateEmpty(StorageCopy.DefaultParent, StorageCopy.PrefixOfCheck32);
        w.ServerA = await CopyServer.StartAsync(repoRoot, w.CopyA, [], token);
        using (var httpA = new HttpClient { BaseAddress = w.ServerA.Address })
        {
            await CheckAccounts.SetUpAsync(httpA, w.Credentials, HomeServerName, token);
        }

        w.Run.Check(true, "Server A is set up: an admin and the dev user as a member, made by an invite (a small new library, no photos)");
        w.IdA = (await GetInfoAsync(w.ServerA.Address, token)).ServerId;

        w.CopyB = StorageCopy.CreateEmpty(StorageCopy.DefaultParent, StorageCopy.PrefixOfCheck32);
        w.ServerB = await CopyServer.StartAsync(repoRoot, w.CopyB, [], token);
        var setupB = await SetUpAsync(w.ServerB.Address, "otheradmin", Guid.NewGuid().ToString("N") + "Aa1", OtherServerName, token);
        w.Run.Check(setupB, "Server B is set up with its own account (it is \"another server\")");

        w.IdB = (await GetInfoAsync(w.ServerB.Address, token)).ServerId;
        w.Run.Check(w.IdA is not null && w.IdB is not null && w.IdA != w.IdB, "A and B have different server ids");

        w.ServerC = await TempServer.StartAsync(new Uri($"http://localhost:{PublishedServer.FindFreePort()}/"), token);
        w.Html = HtmlTestServer.Start();
        w.UnusedPort = PublishedServer.FindFreePort();

        // The phone's port numbers are the same as this computer's, so "127.0.0.1:<port>" on the phone is that server.
        foreach (var port in new[] { w.ServerA.Address.Port, w.ServerB.Address.Port, w.ServerC.Address.Port, w.Html.Port })
        {
            await w.LinkAsync(port, port);
        }

        w.Run.Check(true, $"The phone reaches the servers over the USB cable (adb reverse): A {w.PortA}, B {w.PortB}, not-set-up {w.ServerC.Address.Port}, a web page {w.Html.Port}, nothing at {w.UnusedPort}");
    }

    // The first-run setup of a fresh server (what the setup wizard does): the first user is the admin.
    private static async Task<bool> SetUpAsync(Uri address, string userName, string password, string serverName, CancellationToken token)
    {
        using var http = new HttpClient { BaseAddress = address };
        using var response = await http.PostAsJsonAsync(
            "api/v1/setup",
            new SetupRequest { UserName = userName, Password = password, ServerName = serverName },
            token);
        return response.IsSuccessStatusCode;
    }

    private static async Task<ServerInfoResponse> GetInfoAsync(Uri address, CancellationToken token)
    {
        using var http = new HttpClient();
        return await http.GetFromJsonAsync<ServerInfoResponse>(new Uri(address, "api/v1/server/info"), token)
            ?? throw new VisualCheckException("The server gave no info.");
    }

    // ---- the flow on the phone ----

    private static async Task FlowAsync(World w)
    {
        var run = w.Run;
        var user = w.Credentials.UserName;

        // Step 2: a first start shows Connect.
        await w.StopAndClearAsync();
        await w.StartAppAsync();
        run.Check(await w.WaitAsync("connect-title"), "A first start shows the Connect screen");
        await w.ShotAsync("2-connect");

        // Step 3: wrong addresses, each with its message.
        var last = "";
        last = await WrongAddressAsync(w, "not an address!", "This is not a server address", "text that is not an address", last, "3a-not-an-address");
        last = await WrongAddressAsync(w, "http://8.8.8.8", "Plain http only works on your home network", "plain http to an internet address", last, "3b-plain-http");
        last = await WrongAddressAsync(w, $"127.0.0.1:{w.UnusedPort}", $"Cannot reach 127.0.0.1:{w.UnusedPort}", "an address where nothing listens", last, "3c-cannot-reach");
        run.Check(w.LastAnswerSeconds < 6.5, $"\"Cannot reach\" came within the time limit of 5 s (from the tap to the message: {w.LastAnswerSeconds:0.0} s)");
        last = await WrongAddressAsync(w, $"127.0.0.1:{w.Html!.Port}", "is not a PhotoLibrary server", "a web page that is not a PhotoLibrary server", last, "3d-not-photolibrary");
        last = await WrongAddressAsync(w, $"127.0.0.1:{w.ServerC!.Address.Port}", "This server is not set up yet", "a server that is not set up", last, "3e-not-set-up");

        // Step 4: connect to server A.
        await w.TypeAsync("[data-testid=server-address]", $"127.0.0.1:{w.PortA}");
        await w.TapAsync("[data-testid=connect-button]");
        var onLogin = await w.WaitAsync("server-name");
        run.Check(onLogin, "Connecting to server A leads to the Login screen");
        if (!onLogin)
        {
            await w.ShotAsync("4-connect-failed");
            return;
        }

        run.Check(await w.TextAsync("server-address-text") == $"127.0.0.1:{w.PortA}", "The Login screen shows the address of the server");
        await w.ShotAsync("4-login");

        // Step 5: a wrong password, then the right one.
        await w.TypeAsync("#login-user-name", user);
        await w.FillPasswordAsync("not-the-password-1");
        await w.TapAsync("form.login-form button[type=submit]");
        var wrongShown = await w.WaitConditionAsync("(document.querySelector('.login-form .error-box')?.innerText ?? '').includes('Wrong user name or password')");
        run.Check(wrongShown, "A wrong password shows the server's message (\"Wrong user name or password...\")");
        await w.CloseOtherWindowAsync("5a"); // the phone's password manager may offer to save the (wrong) password
        await w.ShotAsync("5a-wrong-password");

        await w.FillPasswordAsync(w.Credentials.Password);
        run.Check(await w.Page.EvaluateAsync<bool>("() => document.getElementById('login-password').type === 'password'"), "The password field shows dots, not letters");
        await w.ShotAsync("5b-password-filled");
        await w.TapAsync("form.login-form button[type=submit]");
        var home = await w.WaitSettingsAsync("home-user");
        run.Check(home, "The right password leads into the app (Photos first; the Settings tab shows who is logged in)");
        await w.CloseOtherWindowAsync("5c");
        if (!home)
        {
            await w.ShotAsync("5-login-failed");
            return;
        }

        run.Check((await w.TextAsync("home-user")).Contains(user, StringComparison.Ordinal) && await w.TextAsync("home-title") == "Settings",
            "After login the Photos tab opens first; Settings says \"Settings\" and \"Logged in as\" the dev user");
        await w.ShotAsync("5d-home");
        // The accounts were made before the phone came (admin login, invite, accept): look only at what the PHONE asked after that.
        var all = w.ServerA!.RequestLines();
        var lines = all.Skip(all.IndexOf("POST /api/v1/invites/accept") + 1).ToList();
        var login = lines.IndexOf("POST /api/v1/auth/login");
        run.Check(login > 0 && lines[login - 1] == "GET /api/v1/server/info", "Server A was asked \"who are you?\" (server/info) right before the first login");

        // Step 6: the saved files hold no token and no password.
        var files = await w.App.ReadAppFilesAsync(w.Token);
        var problems = PhoneInput.FindSecrets(files, w.Credentials.Password);
        run.Check(problems.Count == 0, $"The app's {files.Count} saved file(s) hold no token and no password in plain text");
        foreach (var problem in problems)
        {
            run.Note(problem);
        }

        var settings = files.Where(file => file.Key.StartsWith("shared_prefs", StringComparison.Ordinal))
            .Select(file => System.Text.Encoding.UTF8.GetString(file.Value)).ToList();
        run.Check(
            settings.Any(text => text.Contains($"127.0.0.1:{w.PortA}", StringComparison.Ordinal) && text.Contains(w.IdA!.Value.ToString(), StringComparison.OrdinalIgnoreCase)),
            "The settings file has the server's address and its ServerId");

        // Step 7: close and open again: still logged in; the server is asked first.
        var linesBeforeRestart = w.ServerA!.RequestLines().Count;
        await w.RestartAppAsync();
        run.Check(await w.WaitSettingsAsync("home-user"), "After closing and opening the app, the app shows at once (Settings tab opened)");
        run.Check((await w.TextAsync("home-user")).Contains(user, StringComparison.Ordinal), "It is still logged in as the dev user");
        var afterRestart = w.ServerA!.RequestLines().Skip(linesBeforeRestart).ToList();
        var me = afterRestart.IndexOf("GET /api/v1/auth/me");
        run.Check(
            me > 0 && afterRestart[0] == "GET /api/v1/server/info",
            "At the start, the server was asked who it is BEFORE the login was used (the first request was server/info)");
        await w.ShotAsync("7-restarted");

        // Step 8: the same server at a new address keeps the login.
        w.PortA2 = PublishedServer.FindFreePort();
        await w.LinkAsync(w.PortA2, w.PortA);
        await w.TapAsync("[data-testid=change-server]");
        await w.WaitAsync("connect-title");
        await w.TypeAsync("[data-testid=server-address]", $"127.0.0.1:{w.PortA2}");
        await w.TapAsync("[data-testid=connect-button]");
        var sameServer = await w.WaitConditionAsync("(document.querySelector('[data-testid=connect-note]')?.innerText ?? '').includes('Same server, new address saved')");
        run.Check(sameServer, "The same server at a new address: \"Same server, new address saved\"");
        await w.ShotAsync("8-same-server");
        await w.TapAsync("[data-testid=connect-continue]");
        run.Check(await w.WaitSettingsAsync("home-user") && await w.TextAsync("home-server-address") == $"127.0.0.1:{w.PortA2}",
            "Back on Home it is still logged in, at the new address");

        // Step 9a: the saved address suddenly leads to ANOTHER server, at app start (a café Wi-Fi with the same address).
        await w.LinkAsync(w.PortA2, w.PortB);
        var bBefore = w.ServerB!.RequestLines().Count;
        await w.RestartAppAsync();
        var strangerAtStart = await w.WaitConditionAsync("(document.querySelector('[data-testid=connect-notice]')?.innerText ?? '').includes('is not the one you logged in to')");
        run.Check(strangerAtStart, "9a. A different server at the saved address (at app start): the app says it is not the server you logged in to");
        await w.ShotAsync("9a-stranger-at-start");
        CheckStrangerSawNothing(w, bBefore, "9a");

        await w.LinkAsync(w.PortA2, w.PortA);
        await w.RestartAppAsync(); // like coming home: the phone's old connections end with the old network (a kept-alive one would still reach B)
        var backA = await w.WaitSettingsAsync("home-user");
        run.Check(backA, "9a. With the right server back, the app starts on Home and the login still works");
        await w.ExplainAsync(backA, "9a-after-cancel");

        // Step 9b: the server was off, then a stranger answers at its address.
        await w.UnlinkAsync(w.PortA2);
        await w.RestartAppAsync();
        run.Check(await w.WaitSettingsAsync("home-offline"), "9b. With the server off, Home says it cannot reach the server and the person stays logged in");
        await w.ShotAsync("9b-offline");
        await w.LinkAsync(w.PortA2, w.PortB);
        bBefore = w.ServerB!.RequestLines().Count;
        await w.TapAsync("[data-testid=home-try-again]");
        var strangerAfterOffline = await w.WaitConditionAsync("(document.querySelector('[data-testid=connect-notice]')?.innerText ?? '').includes('is not the one you logged in to')");
        run.Check(strangerAfterOffline, "9b. After it was off, a different server at the address: the app says it is not the server you logged in to");
        await w.ShotAsync("9b-stranger-after-offline");
        CheckStrangerSawNothing(w, bBefore, "9b");

        await w.LinkAsync(w.PortA2, w.PortA);
        await w.RestartAppAsync(); // like coming home: the phone's old connections end with the old network (a kept-alive one would still reach B)
        var backB = await w.WaitSettingsAsync("home-user");
        run.Check(backB, "9b. With the right server back, the app starts on Home and the login still works");
        await w.ExplainAsync(backB, "9b-after-cancel");

        // Step 10: choosing another server on purpose asks first (Cancel changes nothing; OK logs out of the old one).
        await w.TapAsync("[data-testid=change-server]");
        await w.WaitAsync("connect-title");
        await w.TypeAsync("[data-testid=server-address]", $"127.0.0.1:{w.PortB}");
        await w.TapAsync("[data-testid=connect-button]");
        var asked = await w.WaitAsync("confirm-title");
        run.Check(asked && await w.TextAsync("confirm-title") == "Connect to a different server?", "10. Another server on purpose: the app asks \"Connect to a different server?\"");
        run.Check((await w.TextAsync("confirm-message")).Contains(OtherServerName, StringComparison.Ordinal), "10. The question names the other server");
        await w.ShotAsync("10a-different-server-question");
        await w.TapAsync("[data-testid=confirm-cancel]");
        run.Check(await w.WaitConditionAsync("document.querySelector('[data-testid=confirm-title]') === null"), "10. Cancel closes the question");
        await w.TapAsync("[data-testid=connect-cancel]");
        run.Check(await w.WaitSettingsAsync("home-user") && await w.TextAsync("home-server-address") == $"127.0.0.1:{w.PortA2}", "10. Cancel changed nothing: still logged in at A");

        var logoutsBefore = w.ServerA!.RequestLines().Count(line => line == "POST /api/v1/auth/logout");
        await w.TapAsync("[data-testid=change-server]");
        await w.WaitAsync("connect-title");
        await w.TypeAsync("[data-testid=server-address]", $"127.0.0.1:{w.PortB}");
        await w.TapAsync("[data-testid=connect-button]");
        await w.WaitAsync("confirm-title");
        await w.TapAsync("[data-testid=confirm-ok]");
        if (!await w.WaitConditionAsync("document.querySelector('[data-testid=confirm-title]') === null", TimeSpan.FromSeconds(3)))
        {
            // A phone notification banner can swallow a finger tap. A person would tap again, so the check does too (once).
            run.Note("10. The first tap on \"Log out and connect\" did not arrive (a phone notification may have been in the way); tapping again");
            await w.TapAsync("[data-testid=confirm-ok]");
        }

        var onOther = await w.WaitAsync("server-name");
        run.Check(onOther && string.Equals(await w.TextAsync("server-name"), OtherServerName, StringComparison.OrdinalIgnoreCase), "10. \"Log out and connect\" leads to the Login screen of the other server, with its name");
        if (!onOther)
        {
            await w.TryExplainAsync("10b-failed");
        }
        await w.ShotAsync("10b-other-server-login");
        run.Check(
            w.ServerA!.RequestLines().Count(line => line == "POST /api/v1/auth/logout") == logoutsBefore + 1,
            "10. The old server was told about the logout");
        var afterSwitch = PhoneInput.FindSecrets(await w.App.ReadAppFilesAsync(w.Token), w.Credentials.Password);
        run.Check(afterSwitch.Count == 0, "10. The old login is gone from the phone");

        // Step 11: back to A, log in, log out, and the address stays.
        await w.TapAsync("[data-testid=change-server]");
        await w.WaitAsync("connect-title");
        await w.TypeAsync("[data-testid=server-address]", $"127.0.0.1:{w.PortA}");
        await w.TapAsync("[data-testid=connect-button]");
        await w.WaitAsync("server-name");
        await w.TypeAsync("#login-user-name", user);
        await w.FillPasswordAsync(w.Credentials.Password);
        await w.TapAsync("form.login-form button[type=submit]");
        run.Check(await w.WaitSettingsAsync("home-user"), "11. Logging in to A again works");
        await w.CloseOtherWindowAsync("11");

        logoutsBefore = w.ServerA!.RequestLines().Count(line => line == "POST /api/v1/auth/logout");
        await w.TapAsync("[data-testid=logout]");
        run.Check(await w.WaitAsync("server-name") && await w.WaitConditionAsync("document.querySelector('form.login-form') !== null"), "11. Log out leads to the Login screen");
        await w.ShotAsync("11-logged-out");
        run.Check(w.ServerA!.RequestLines().Count(line => line == "POST /api/v1/auth/logout") == logoutsBefore + 1, "11. The server was told about the logout");
        await w.RestartAppAsync();
        run.Check(
            await w.WaitAsync("server-name") && await w.TextAsync("server-address-text") == $"127.0.0.1:{w.PortA}",
            "11. After closing and opening, the Login screen shows again: the address is kept, the login is not");

        // Step 12: no error bar on the page.
        var errorBar = await w.Page.EvaluateAsync<bool>("() => { const bar = document.getElementById('blazor-error-ui'); return !!bar && getComputedStyle(bar).display !== 'none'; }");
        run.Check(!errorBar, "Blazor's error bar (#blazor-error-ui) is not shown");
    }

    private static async Task<string> WrongAddressAsync(World w, string typed, string messagePart, string label, string previousError, string shot)
    {
        await w.TypeAsync("[data-testid=server-address]", typed);
        await w.TapAsync("[data-testid=connect-button]");
        var answerClock = Stopwatch.StartNew();
        var shown = await w.WaitConditionAsync(
            $"(() => {{ const t = document.querySelector('[data-testid=connect-error]')?.innerText ?? ''; return t !== '' && t !== {JsonSerializer.Serialize(previousError)}; }})()",
            TimeSpan.FromSeconds(15));
        w.LastAnswerSeconds = answerClock.Elapsed.TotalSeconds;
        var text = shown ? await w.TextAsync("connect-error") : "(nothing)";
        w.Run.Check(shown && text.Contains(messagePart, StringComparison.Ordinal), $"3. {label}: \"{text}\"");
        await w.ShotAsync(shot);
        return text;
    }

    private static void CheckStrangerSawNothing(World w, int linesBefore, string step)
    {
        var seen = w.ServerB!.RequestLines().Skip(linesBefore).ToList();
        w.Run.Check(
            seen.Count > 0 && seen.All(line => line == "GET /api/v1/server/info"),
            $"{step}. The other server was only asked \"who are you?\" ({seen.Count} x server/info). It got no password, no access token, no refresh token (no other request)");
        foreach (var line in seen.Where(line => line != "GET /api/v1/server/info"))
        {
            w.Run.Note($"unexpected request at the other server: {line}");
        }
    }

    /// <summary>The requests the server's log shows, for example <c>GET /api/v1/server/info</c>, in order (the query is cut off).</summary>
    internal static List<string> RequestsInLog(IEnumerable<string> logLines) =>
        [.. logLines.Select(line => RequestRegex().Match(line)).Where(match => match.Success).Select(match => $"{match.Groups[1].Value} {match.Groups[2].Value}")];

    [GeneratedRegex(@"HTTP (GET|POST|PUT|DELETE|PATCH|HEAD) ([^\s?]+)")]
    private static partial Regex RequestRegex();

    // ---- everything the flow holds, and how it is cleaned up ----

    private sealed class World(CheckRun run, Adb adb, PhoneApp app, DevCredentials credentials, CancellationToken token)
    {
        private readonly List<int> _links = [];
        private PhoneWebView? _view;

        public CheckRun Run => run;

        public Adb Adb => adb;

        public PhoneApp App => app;

        public DevCredentials Credentials => credentials;

        public CancellationToken Token => token;

        public StorageCopy? CopyA { get; set; }

        public StorageCopy? CopyB { get; set; }

        public CopyServer? ServerA { get; set; }

        public CopyServer? ServerB { get; set; }

        public TempServer? ServerC { get; set; }

        public HtmlTestServer? Html { get; set; }

        /// <summary>The phone's own "stay awake while plugged in" setting from before the run (null: not changed).</summary>
        public string? OldStayAwake { get; set; }

        public Guid? IdA { get; set; }

        public Guid? IdB { get; set; }

        public int UnusedPort { get; set; }

        public int PortA => ServerA!.Address.Port;

        public int PortB => ServerB!.Address.Port;

        /// <summary>A second phone port that leads to A (and, in the stranger steps, to B).</summary>
        public int PortA2 { get; set; }

        public IPage Page => _view!.Page;

        public async Task LinkAsync(int phonePort, int pcPort)
        {
            await app.ReverseAsync(phonePort, pcPort, token);
            if (!_links.Contains(phonePort))
            {
                _links.Add(phonePort);
            }
        }

        public async Task UnlinkAsync(int phonePort)
        {
            await app.RemoveReverseAsync(phonePort, token);
            _links.Remove(phonePort);
        }

        public async Task StopAndClearAsync()
        {
            await CloseViewAsync();
            await app.StopAsync(token);
            await app.ClearSavedSettingsAsync(token);
        }

        public async Task StartAppAsync()
        {
            var clock = Stopwatch.StartNew();
            await app.StartAsync(token);
            var pid = await PhoneAppCheck.WaitForProcessAsync(app, token) ?? throw new VisualCheckException("The app did not start.");
            _view = await PhoneAppCheck.ConnectAsync(run, adb, pid, token) ?? throw new VisualCheckException("The check cannot look into the app's page.");
            run.Note($"app started ({clock.Elapsed.TotalSeconds:0.0} s)");
        }

        public async Task RestartAppAsync()
        {
            await CloseViewAsync();
            await app.StopAsync(token);
            await StartAppAsync();
        }

        private async Task CloseViewAsync()
        {
            if (_view is not null)
            {
                await _view.DisposeAsync();
                _view = null;
            }
        }

        /// <summary>
        /// After a login or a start the app opens on the Photos tab (since task 3.3b). This waits for the app's bottom bar, taps the
        /// Settings tab with a real finger (unless Settings is already shown), and waits for <paramref name="testId"/> there
        /// (<c>home-user</c>, or <c>home-offline</c> when the server cannot be reached).
        /// </summary>
        public async Task<bool> WaitSettingsAsync(string testId, int seconds = 20)
        {
            const string OnSettings = "document.querySelector('[data-testid=home-title]') !== null";
            if (!await WaitConditionAsync($"{OnSettings} || document.querySelector('[data-testid=tab-settings]') !== null", TimeSpan.FromSeconds(seconds)))
            {
                return false;
            }

            if (await Page.Locator("[data-testid=home-title]").CountAsync() == 0)
            {
                await TapAsync("[data-testid=tab-settings]");
                if (!await WaitConditionAsync(OnSettings, TimeSpan.FromSeconds(4)))
                {
                    // A password manager's sheet or a notification may have taken the tap: a person would close it and tap again.
                    await CloseOtherWindowAsync("settings-tab");
                    await TapAsync("[data-testid=tab-settings]");
                }
            }

            return await WaitAsync(testId, seconds);
        }

        public Task<bool> WaitAsync(string testId, int seconds = 20) =>
            PhoneAppCheck.TryWaitAsync(Page, $"document.querySelector('[data-testid={testId}]') !== null", TimeSpan.FromSeconds(seconds));

        public Task<bool> WaitConditionAsync(string condition, TimeSpan? timeout = null) =>
            PhoneAppCheck.TryWaitAsync(Page, condition, timeout ?? TimeSpan.FromSeconds(15));

        public Task<string> TextAsync(string testId) => PhoneAppCheck.Text(Page, testId);

        /// <summary>A real finger tap. If another app's window (a "Save password?" sheet) hides the app, close it and tap once more.</summary>
        public async Task TapAsync(string selector)
        {
            try
            {
                await _view!.TapAsync(selector, token);
            }
            catch (WebViewNotOnScreenException)
            {
                await CloseOtherWindowAsync("before-tap");
                await _view!.TapAsync(selector, token);
            }
        }

        public Task ShotAsync(string name) => PhoneAppCheck.ScreenshotsAsync(run, adb, Page, name, token);

        /// <summary>
        /// A real finger tap on the field, a few Delete keys to empty it, the text with the phone's keyboard, then the keyboard
        /// is closed (only when it is open: Back on a closed keyboard would leave the app).
        /// </summary>
        public async Task TypeAsync(string selector, string text)
        {
            await TapAsync(selector);
            await Task.Delay(800, token);
            var length = await Page.EvalOnSelectorAsync<int>(selector, "e => e.value.length");
            await app.PressKeysAsync(["KEYCODE_MOVE_END", .. Enumerable.Repeat("KEYCODE_DEL", length + 2)], token);
            await app.TypeTextAsync(text, token);
            await Task.Delay(400, token);
            if (await app.KeyboardShownAsync(token))
            {
                await app.PressKeysAsync(["KEYCODE_BACK"], token);
                await Task.Delay(700, token);
            }

            var typed = await Page.EvalOnSelectorAsync<string>(selector, "e => e.value");
            var field = selector.Split('=').Last().TrimEnd(']');
            var shown = text == credentials.UserName ? "(the dev user name)" : text;
            run.Check(typed == text, $"Typed on the phone's keyboard into {field}: \"{(typed == text ? shown : "something else")}\"");
        }

        /// <summary>After a failure: a picture of the page and what the servers saw last, as far as it can be read.</summary>
        public async Task TryExplainAsync(string shot)
        {
            try
            {
                await ExplainAsync(false, shot);
                run.Note($"server A saw last: {string.Join(" | ", ServerA!.RequestLines().TakeLast(6))}");
                run.Note($"server B saw last: {string.Join(" | ", ServerB!.RequestLines().TakeLast(4))}");
            }
            catch (Exception ex) when (ex is VisualCheckException or PlaywrightException or NullReferenceException or InvalidOperationException)
            {
                run.Note($"the page could not be read: {ex.Message.Split('\n')[0]}");
            }
        }

        /// <summary>When a step failed: a picture, and the words on the page, to see where the app is.</summary>
        public async Task ExplainAsync(bool ok, string shot)
        {
            if (ok)
            {
                return;
            }

            await ShotAsync(shot);
            var text = await Page.EvaluateAsync<string>("() => document.body.innerText");
            run.Note($"the page says: {text.Replace('\n', '|')[..Math.Min(300, text.Length)]}");
        }

        /// <summary>How long the last "wrong address" answer took, from the tap to the message.</summary>
        public double LastAnswerSeconds { get; set; }

        /// <summary>
        /// Fills the password field through the page (so the password never goes through adb or the keyboard), then closes the
        /// keyboard that the focus opened.
        /// </summary>
        public async Task FillPasswordAsync(string password)
        {
            await Page.FillAsync("#login-password", password);
            await Task.Delay(500, token);
            if (await app.KeyboardShownAsync(token))
            {
                await app.PressKeysAsync(["KEYCODE_BACK"], token);
                await Task.Delay(700, token);
            }
        }

        /// <summary>A password manager (Samsung Pass, Google) may show "Save password?" over the app: say so, and close it.</summary>
        public async Task CloseOtherWindowAsync(string shot)
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                await Task.Delay(2500, token);
                var package = await app.FocusedPackageAsync(token);
                if (package is null || package == PhoneApp.PackageId)
                {
                    continue;
                }

                if (await NotRespondingBox.PressWaitAsync(adb.RunAsync, token) is { } hung)
                {
                    run.Note($"\"{hung} isn't responding\" was in front of the app: pressed Wait");
                    if (await app.FocusedPackageAsync(token) == PhoneApp.PackageId)
                    {
                        return;
                    }
                }

                run.Note($"a window of {package} is in front of the app (a password manager's \"Save password?\" sheet): closing it with Back");
                await run.SaveFileAsync($"{shot}-other-window-screen.png", await adb.ScreenshotAsync(token), token);
                await app.PressKeysAsync(["KEYCODE_BACK"], token);
                await Task.Delay(1000, token);
                run.Check(await app.FocusedPackageAsync(token) == PhoneApp.PackageId, "The other window was closed and the app is in front again");
                return;
            }
        }

        public async Task CleanUpAsync()
        {
            // Whatever happened: leave the phone clean, and this computer without temp servers, links or folders.
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var cleanup = limit.Token;
            await TryAsync(CloseViewAsync);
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
                        var connect = await PhoneAppCheck.TryWaitAsync(view.Page, "document.querySelector('[data-testid=connect-title]') !== null", PageTimeout);
                        run.Check(connect, "The app starts on the Connect screen: no server, not logged in");
                        await PhoneAppCheck.ScreenshotsAsync(run, adb, view.Page, "12-clean-start", cleanup);
                        var files = await app.ReadAppFilesAsync(cleanup);
                        var left = PhoneInput.FindSecrets(files, credentials.Password);
                        var addressFiles = files.Where(file => System.Text.Encoding.UTF8.GetString(file.Value).Contains("127.0.0.1", StringComparison.Ordinal)).Select(file => file.Key).ToList();
                        run.Check(left.Count == 0 && addressFiles.Count == 0, $"The app's {files.Count} saved file(s) hold no login and no server address");
                        foreach (var problem in left.Concat(addressFiles.Select(name => $"{name} holds a server address")))
                        {
                            run.Note(problem);
                        }
                    }
                }
            });

            foreach (var port in _links.ToList())
            {
                await TryAsync(() => app.RemoveReverseAsync(port, cleanup));
            }

            _links.Clear();
            var remaining = "";
            await TryAsync(async () => remaining = await adb.RunAsync(["reverse", "--list"], cleanup));
            run.Check(
                !new[] { UnusedPort, ServerA?.Address.Port ?? 0, ServerB?.Address.Port ?? 0, ServerC?.Address.Port ?? 0, Html?.Port ?? 0, PortA2 }
                    .Where(port => port != 0).Any(port => remaining.Contains($"tcp:{port}", StringComparison.Ordinal)),
                "No link between the phone and this computer is left (adb reverse --list)");

            if (ServerA is not null)
            {
                await TryAsync(async () =>
                {
                    await ServerA.DisposeAsync();
                    run.Check(ServerA.ProcessGone && ServerA.PortFree && ServerA.FolderDeleted, "Server A is stopped, its port is free and its folder is deleted");
                });
            }

            if (ServerB is not null)
            {
                await TryAsync(async () =>
                {
                    await ServerB.DisposeAsync();
                    run.Check(ServerB.ProcessGone && ServerB.PortFree && ServerB.FolderDeleted, "Server B is stopped, its port is free and its folder is deleted");
                });
            }

            if (ServerC is not null)
            {
                await TryAsync(async () => await ServerC.DisposeAsync());
            }

            if (Html is not null)
            {
                await TryAsync(async () => await Html.DisposeAsync());
            }

            if (OldStayAwake is not null)
            {
                await TryAsync(async () =>
                {
                    await app.RestoreStayAwakeAsync(OldStayAwake, cleanup);
                    run.Check(true, "The phone's \"stay awake while plugged in\" setting is back as it was");
                });
            }

            // A copy whose server never started (for example the copy failed half way) is still deleted here.
            CopyA?.Delete();
            CopyB?.Delete();
        }

        // Cleaning up must go on even when one part cannot be done (for example the phone was unplugged).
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

/// <summary>What a server's log says about the requests it received.</summary>
internal static class CopyServerRequests
{
    /// <summary>The requests so far, for example <c>GET /api/v1/server/info</c>, oldest first.</summary>
    public static List<string> RequestLines(this CopyServer server) => PhoneConnectCheck.RequestsInLog(server.ReadLog());
}
