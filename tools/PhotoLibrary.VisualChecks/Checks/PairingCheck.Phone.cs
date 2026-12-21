using System.Diagnostics;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.Playwright;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.VisualChecks.Phone;
using PhotoLibrary.VisualChecks.Accounts;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Part B of check 3.5: the real phone. Every tap is a real finger tap, Back is the real Back key, the page is read through the WebView debug
/// link. No tool can show a picture to a real camera, so the check "scans" in the way the plan describes (decision Q6): it reads the QR picture
/// from the web page with ZXing, writes its text into the Debug app's scan file (<c>run-as</c>, Debug builds only) and really taps
/// "Scan QR code": the app then runs the very same code as after a camera scan. The only thing not tried here is the camera picture itself
/// (the owner's hand test with the real camera passed on 2026-12-10).
/// <para>
/// The check's own small server (a NEW empty library, temp folder prefix <c>3.5-</c>, <c>.devdata</c> is never opened) gives its QR codes the address
/// <c>http://127.0.0.1:5999</c> (<c>--PairingAddresses:0</c>); the phone's port 5999 leads to that server through <c>adb reverse</c>. Pairing codes live
/// 1 minute and access tokens 1 minute, so "expired" and "logged out by the server" can be seen in a short run.
/// </para>
/// </summary>
public sealed partial class PairingCheck
{
    /// <summary>A device row of the PHONE: not the pairing helper's, not a web page's ("Web: ..."), and not a login the check tool made while it set up the server's accounts (since task 4.6c; gate 4.6j found the check counted those as phones).</summary>
    internal static bool IsPhoneDevice(string deviceName, string helperName) =>
        deviceName != helperName && !deviceName.StartsWith("Web:", StringComparison.Ordinal) && !Accounts.CheckAccounts.IsOwnLogin(deviceName);

    private const int PhonePort = 5999;
    private const string TooManyPairTriesText = "Too many tries. Wait a minute, then scan the code again.";
    private const string TooManyLoginTriesText = "Too many tries. Wait a minute and try again.";

    private async Task PartBAsync(string repoRoot, CancellationToken token)
    {
        var run = _run;
        run.Note("Part B: the phone");
        var adb = await Adb.ConnectAsync(Environment.GetEnvironmentVariable("ANDROID_HOME"), run.Device, token);
        var app = new PhoneApp(adb);
        run.Check(true, $"[phone] One phone is connected ({adb.Serial})");
        await PhoneAppCheck.WakeAndCheckUnlockedAsync(run, adb, token);

        var flow = new PhoneFlow(this, run, adb, app, token);
        string? oldStayAwake = null;
        string? oldDnd = null;
        try
        {
            await flow.StartServerAsync(repoRoot);

            var (installed, tail) = await PhoneApp.InstallAsync(repoRoot, adb, token);
            run.Check(installed, "[phone] The app builds and installs on the phone (dotnet build -t:Install)");
            if (!installed)
            {
                run.Note(tail);
                return;
            }

            oldStayAwake = await app.StayAwakeSettingAsync(token);
            await app.KeepScreenOnWhilePluggedInAsync(token);
            oldDnd = await app.DoNotDisturbModeAsync(token);
            await app.BlockNotificationsAsync(token);
            run.Note("the screen is kept on and Do Not Disturb is on (the old settings are put back at the end)");
            await PhoneAppCheck.WakeAndCheckUnlockedAsync(run, adb, token);

            try
            {
                await flow.RunAsync();
            }
            catch (Exception ex) when (ex is VisualCheckException or PlaywrightException or TimeoutException)
            {
                // One step that cannot go on must not hide the clean-up and the closing checks.
                run.Check(false, $"[phone] The check could not go on: {ex.Message.Split('\n')[0]}");
                await flow.TryExplainAsync("stopped");
            }
        }
        finally
        {
            await flow.CleanUpAsync(oldStayAwake, oldDnd);
        }
    }

    /// <summary>Everything Part B holds, so the steps stay short and the clean-up can always find it.</summary>
    private sealed class PhoneFlow(PairingCheck check, CheckRun run, Adb adb, PhoneApp app, CancellationToken token)
    {
        private readonly PhoneDriver _d = new(run, adb, app, check._credentials, token);
        private StorageCopy? _copy;
        private CopyServer? _server;
        private PairingApi? _api;
        private IPage? _web;
        private Guid _serverId;
        private string _firstQr = "";

        private Uri Server => _server!.Address;

        // ---------------------------------------------------------------------------------------------------------------
        // the server
        // ---------------------------------------------------------------------------------------------------------------

        public async Task StartServerAsync(string repoRoot)
        {
            _copy = StorageCopy.CreateEmpty(StorageCopy.DefaultParent, StorageCopy.PrefixOfCheck35);
            _server = await CopyServer.StartAsync(
                repoRoot,
                _copy,
                ["--PairingAddresses:0", FixedAddress, "--Auth:PairingCodeMinutes", "1", "--Auth:AccessTokenMinutes", "1"],
                token);
            using var http = new HttpClient { BaseAddress = Server };
            await CheckAccounts.SetUpAsync(http, check._credentials, ServerName, token);
            run.Check(true, "[phone] The check's own server is set up: an admin and the dev user as a member, made by an invite (a small new library, nothing from .devdata)");

            _api = new PairingApi(new UriBuilder(Server) { Host = "127.0.0.1" }.Uri, check._credentials) /* the phone arrives from 127.0.0.1 (adb reverse): this computer must use the same address, or the counters differ */;
            _serverId = await _api.ServerIdAsync(token);
            await _d.LinkAsync(PhonePort, Server.Port);
            run.Check(true, $"[phone] The phone's port {PhonePort} leads to the server (adb reverse); its codes say {FixedAddress}");
        }

        // ---------------------------------------------------------------------------------------------------------------
        // the steps
        // ---------------------------------------------------------------------------------------------------------------

        public async Task RunAsync()
        {
            await Step1FreshAppAsync();
            await Step2ScannerBackAsync();
            if (!await Step3PairWithTheWebPageAsync())
            {
                return;
            }

            var expired = await Step11NotMeAsync();
            await Step5ExpiredAsync(expired);
            await Step4UsedAsync();
            await Step6CancelledAsync();
            await Step7OtherServerAsync();
            await Step8PublicHttpAsync();
            await Step9NotAPairingCodeAsync();
            await Step10LoggedInAsync();
            await Step13TooManyTriesAsync();

            // No Blazor error bar, no console error in the whole run.
            var errorBar = await _d.Page.EvaluateAsync<bool>("() => { const bar = document.getElementById('blazor-error-ui'); return !!bar && getComputedStyle(bar).display !== 'none'; }");
            run.Check(!errorBar, "[phone] Blazor's error bar (#blazor-error-ui) is not shown");
            run.Check(_d.ConsoleProblems.Count == 0, $"[phone] The app's page printed no console error or warning ({_d.ConsoleProblems.Count})");
            foreach (var problem in _d.ConsoleProblems.Take(5))
            {
                run.Note(problem);
            }
        }

        // 1. A fresh app shows the scan button and the address box.
        private async Task Step1FreshAppAsync()
        {
            await app.DeleteScanFileAsync(token);
            await _d.StopAndClearAsync();
            await _d.StartAppAsync();
            run.Check(await _d.WaitAsync("connect-title"), "[1] A first start shows the Connect screen");
            run.Check(
                await _d.ExistsAsync("scan-button") && await _d.TextAsync("scan-button") == "Scan QR code" && await _d.ExistsAsync("server-address"),
                "[1] Connect has the big \"Scan QR code\" button and the address box below it (typing an address stays possible)");
            run.Check(
                await _d.Page.EvaluateAsync<bool>("() => document.querySelector('[data-testid=scan-button]').getBoundingClientRect().top < document.querySelector('[data-testid=server-address]').getBoundingClientRect().top"),
                "[1] \"Scan QR code\" is above the address box");
            await _d.ShotAsync("B1-connect");
        }

        // 2. No scan file: the real tap opens Google's scanner, the real Back key closes it, the app says "Scan cancelled." calmly.
        private async Task Step2ScannerBackAsync()
        {
            var processBefore = await app.ProcessIdAsync(token);
            await _d.TapAsync("[data-testid=scan-button]");

            string? front = null;
            var stopAt = DateTime.UtcNow.AddSeconds(40);
            while (DateTime.UtcNow < stopAt)
            {
                front = await app.FocusedPackageAsync(token);
                if (front is not null && front != PhoneApp.PackageId)
                {
                    break;
                }

                await Task.Delay(500, token);
            }

            var scannerOpened = front is not null && front != PhoneApp.PackageId;
            run.Check(
                scannerOpened && front!.StartsWith("com.google.android", StringComparison.Ordinal),
                $"[2] A real tap on \"Scan QR code\" (no scan file) opens Google's scanner: the window in front is {front ?? "(none)"}");
            await Task.Delay(1500, token); // let the scanner draw its camera view
            await run.SaveFileAsync("B2-google-scanner-screen.png", await adb.ScreenshotAsync(token), token);

            await app.PressBackAsync(token); // the real Back key
            var back = false;
            stopAt = DateTime.UtcNow.AddSeconds(15);
            while (DateTime.UtcNow < stopAt && !back)
            {
                back = await app.IsInFrontAsync(token);
                await Task.Delay(400, token);
            }

            run.Check(back, "[2] Back closes Google's scanner and the PhotoLibrary app is in front again");
            await _d.ReconnectViewAsync(); // the page was in the background: look at it again
            run.Check(await _d.WaitAsync("scan-note", 10), "[2] The app says it calmly (a grey note, no red box)");
            run.Check(await _d.TextAsync("scan-note") == "Scan cancelled.", "[2] The note says \"Scan cancelled.\"");
            run.Check(!await _d.ExistsAsync("scan-error") && await _d.ExistsAsync("connect-title"), "[2] No error box, still on the Connect screen");
            run.Check(await app.ProcessIdAsync(token) == processBefore, "[2] The app was not closed (same process)");
            run.Check(await _d.Page.EvaluateAsync<bool>("() => !document.querySelector('[data-testid=scan-button]').disabled"), "[2] The scan button works again");
            await _d.ShotAsync("B2-scan-cancelled");
        }

        // 3. The web page shows the QR code, the check reads it with ZXing, "scans" it, and the phone is logged in.
        private async Task<bool> Step3PairWithTheWebPageAsync()
        {
            _web = await run.NewPageAsync(1280, 800);
            run.ExpectErrorAnswer("/api/v1/auth/login", 401);
            run.ExpectErrorAnswer("/api/v1/devices/pair", 401);
            await check.PageLoginAsync(_web, Server);
            await _web.GetByTestId("nav-connect-phone").ClickAsync();
            var created = await MakeCodeAsync(_web, "show-qr");
            run.Check(created is not null, "[3] The web page's \"Show QR code\" made a code");
            if (created is null)
            {
                return false;
            }

            var qr = _web.GetByTestId("pairing-qr");
            await qr.WaitForAsync(Opts);
            await _web.WaitForFunctionAsync("() => { const i = document.querySelector('[data-testid=pairing-qr]'); return i && i.complete && i.naturalWidth > 0; }");
            var decoded = QrReader.Decode(await qr.ScreenshotAsync());
            run.Check(decoded == created.PairingLink, "[3] The QR picture on the page, read back with ZXing, is the link the API made");
            if (decoded is null)
            {
                return false;
            }

            _firstQr = decoded;
            await _d.ShotAsync("B3a-before-scan");

            var infoLines = _server!.RequestLines().Count;
            var outcome = await ScanAsync(decoded, "B3b-after-scan");
            var reachedPhotos = outcome.Kind == "tabs";
            run.Check(reachedPhotos, $"[3] Tap \"Scan QR code\" with the QR text: the app opens the Photos screen ({outcome})");
            if (!reachedPhotos)
            {
                return false;
            }

            var reachedAt = Stopwatch.StartNew();
            var chip = await _d.WaitConditionAsync("document.querySelector('[data-testid=server-chip]')?.dataset.status === 'on'", TimeSpan.FromSeconds(25));
            run.Check(chip, "[3] The chip says \"Server is on\"");

            var connected = _web.GetByTestId("pairing-connected");
            var connectedShown = true;
            try
            {
                await connected.WaitForAsync(new LocatorWaitForOptions { Timeout = 5_000 });
            }
            catch (TimeoutException)
            {
                connectedShown = false;
            }

            run.Check(connectedShown, $"[3] The web page says the phone is connected within 5 s of the phone being in ({reachedAt.Elapsed.TotalSeconds:0.0} s)");
            var phoneName = Devices(PairingApi.HelperDeviceName).FirstOrDefault().Name;
            run.Check(
                !string.IsNullOrEmpty(phoneName) && connectedShown && (await connected.InnerTextAsync()).Contains($"{phoneName} is now connected", StringComparison.Ordinal),
                $"[3] The page names the phone like the server's new device: \"{phoneName}\"");
            run.Check(Devices(PairingApi.HelperDeviceName).Count == 1, "[3] The server has exactly one new device for the phone");
            await run.ScreenshotAsync(_web, "B3c-web-connected.png");

            var lines = _server!.RequestLines().Skip(infoLines).ToList();
            var pair = lines.IndexOf("POST /api/v1/devices/pair");
            run.Check(
                pair > 0 && lines[pair - 1] == "GET /api/v1/server/info" && lines.Count(line => line == "POST /api/v1/devices/pair") == 1,
                "[3] The server was asked \"who are you?\" right before the one pairing request");
            await NoSecretsOnPhoneAsync("[3]", CodeOf(decoded));
            return true;
        }

        // 11. "That was not me" on the web page: the phone is logged out within about a minute. (Also makes the phone ready for steps 4 to 9.)
        private async Task<Stopwatch> Step11NotMeAsync()
        {
            await _web!.GetByTestId("pairing-not-me").ClickAsync();
            await _web.GetByTestId("pairing-logged-out").WaitForAsync(Opts);
            var clicked = Stopwatch.StartNew();
            // The next code is made now: it is the one the expiry step uses, and nothing may make another code before that
            // (a new code cancels the older unused ones).
            var expiring = await _api!.MakeCodeAsync(token);
            _expiringLink = expiring.PairingLink;
            var expiringAge = Stopwatch.StartNew();

            var onLogin = await _d.WaitConditionAsync(
                "document.querySelector('form.login-form') !== null && document.querySelector('[data-testid=server-name]') !== null",
                TimeSpan.FromSeconds(75));
            run.Check(onLogin, $"[11] \"That was not me\" on the web page: within about a minute (access token 1 min) the app is on Login ({clicked.Elapsed.TotalSeconds:0} s)");
            await _d.ShotAsync("B11-logged-out-by-server");
            var active = ActiveLogins(PairingApi.HelperDeviceName);
            run.Check(active == 0, $"[11] The phone's login on the server is revoked ({active} active)");
            await NoSecretsOnPhoneAsync("[11]", CodeOf(_firstQr));
            return expiringAge;
        }

        private string _expiringLink = "";

        // 5. An expired code.
        private async Task Step5ExpiredAsync(Stopwatch age)
        {
            var wait = TimeSpan.FromSeconds(66) - age.Elapsed;
            if (wait > TimeSpan.Zero)
            {
                run.Note($"waiting {wait.TotalSeconds:0} s so the 1-minute code is really old");
                await Task.Delay(wait, token);
            }

            var outcome = await ScanAsync(_expiringLink, "B5-expired");
            run.Check(
                outcome.Kind == "login-notice" && outcome.Text == "This code has expired.",
                $"[5] An expired code: Login says \"This code has expired.\" ({outcome})");
            await NoSecretsOnPhoneAsync("[5]", CodeOf(_expiringLink));
        }

        // 4. A used code.
        private async Task Step4UsedAsync()
        {
            var outcome = await ScanAsync(_firstQr, "B4-used");
            run.Check(
                outcome.Kind == "login-notice" && outcome.Text == "This code was already used.",
                $"[4] The first code again: Login says \"This code was already used.\" ({outcome})");
            await NoSecretsOnPhoneAsync("[4]", CodeOf(_firstQr));
        }

        // 6. A cancelled code: a new code cancels the older one.
        private async Task Step6CancelledAsync()
        {
            var first = await _api!.MakeCodeAsync(token);
            var second = await _api.MakeCodeAsync(token); // "Make a new code" cancels the first
            var outcome = await ScanAsync(first.PairingLink, "B6-cancelled");
            run.Check(
                outcome.Kind == "login-notice" && outcome.Text == "This code is not valid.",
                $"[6] A code that a newer code cancelled: Login says \"This code is not valid.\" ({outcome})");
            await NoSecretsOnPhoneAsync("[6]", CodeOf(first.PairingLink));
            _unusedCode = second;
        }

        private PhotoLibrary.Contracts.Devices.PairingCodeResponse? _unusedCode;

        // 7. A QR code of another server: the address is this server's, the id is not.
        private async Task Step7OtherServerAsync()
        {
            var text = QrText(FixedAddress, Guid.NewGuid().ToString("N"), RandomCode());
            var pairsBefore = PairRequests();
            var outcome = await ScanAsync(text, "B7-other-server");
            run.Check(
                outcome.Kind == "scan-error" && outcome.Text == "This QR code belongs to another server.",
                $"[7] A QR code for another server: \"This QR code belongs to another server.\" ({outcome})");
            run.Check(PairRequests() == pairsBefore, "[7] The server got NO pairing request (the code was not sent to a server with another id)");
            run.Check(await _d.ExistsAsync("connect-title"), "[7] The app stays on Connect");
        }

        // 8. A public plain-http address is refused before anything is sent.
        private async Task Step8PublicHttpAsync()
        {
            var linesBefore = NonStatusLines().Count; var scanStarted = DateTime.Now;
            var text = QrText("http://8.8.8.8:5080", _serverId.ToString("N"), RandomCode());
            var outcome = await ScanAsync(text, "B8-public-http");
            run.Check(
                outcome.Kind == "scan-error" && outcome.Text.StartsWith("Plain http only works on your home network", StringComparison.Ordinal),
                $"[8] A QR with http://8.8.8.8:5080: the home-network message ({outcome})");
            CheckNothingSent(linesBefore, scanStarted, "[8] Nothing was sent: the server's log has no new request");
        }

        // 9. Text that is not a pairing code.
        private async Task Step9NotAPairingCodeAsync()
        {
            foreach (var (text, label, shot) in new[] { ("hello world", "plain text", "B9a-plain-text"), ("https://example.com/", "a web site link", "B9b-web-link") })
            {
                var linesBefore = NonStatusLines().Count; var scanStarted = DateTime.Now;
                var outcome = await ScanAsync(text, shot);
                run.Check(
                    outcome.Kind == "scan-error" && outcome.Text == "This is not a PhotoLibrary pairing code.",
                    $"[9] {label}: \"This is not a PhotoLibrary pairing code.\" ({outcome})");
                CheckNothingSent(linesBefore, scanStarted, $"[9] {label}: nothing was sent");
            }
        }

        // 10. Scanning while already logged in: the question, Cancel keeps the login, "Log in with this code" replaces it.
        private async Task Step10LoggedInAsync()
        {
            var first = _unusedCode ?? await _api!.MakeCodeAsync(token);
            var paired = await ScanAsync(first.PairingLink, "B10a-pair");
            run.Check(paired.Kind == "tabs", $"[10] A valid code on a phone that is not logged in logs it in ({paired})");
            if (paired.Kind != "tabs")
            {
                return;
            }

            var devicesBeforeStep = Devices(PairingApi.HelperDeviceName);
            var oldDevice = devicesBeforeStep.Last(); // the phone's login from step 3 is revoked already; this one is the live login
            var y = await _api!.MakeCodeAsync(token);
            var question = await ScanAsync(y.PairingLink, "B10b-question");
            run.Check(
                question.Kind == "question" && await _d.TextAsync("confirm-title") == "Log in with this code?"
                    && (await _d.TextAsync("confirm-message")).Contains("already logged in", StringComparison.Ordinal),
                $"[10] Scanning while logged in: the app asks \"Log in with this code?\" ({question})");

            await _d.TapAsync("[data-testid=confirm-cancel]");
            run.Check(await _d.WaitConditionAsync("document.querySelector('[data-testid=confirm-title]') === null"), "[10] Cancel closes the question");
            run.Check(
                Devices(PairingApi.HelperDeviceName).Count == devicesBeforeStep.Count && ActiveLoginsOf(oldDevice.Id) == 1,
                "[10] Cancel changed nothing on the server: still one device, still logged in");
            await _d.TapAsync("[data-testid=connect-cancel]");
            run.Check(await WaitSettingsAsync("home-user"), "[10] After Cancel the app is still logged in (Settings shows the user)");

            var again = await ScanAsync(y.PairingLink, "B10c-question-again"); // Cancel did not use the code up
            run.Check(again.Kind == "question", $"[10] The same code asks again after Cancel ({again})");
            await _d.TapAsync("[data-testid=confirm-ok]");
            var done = await WaitOutcomeAsync(TimeSpan.FromSeconds(30), afterOk: true);
            run.Check(done.Kind == "tabs", $"[10] \"Log in with this code\" leads to Photos ({done})");

            var devices = Devices(PairingApi.HelperDeviceName);
            run.Check(devices.Count == devicesBeforeStep.Count + 1, $"[10] The server now has one more device of the phone ({devices.Count}, before {devicesBeforeStep.Count})");
            if (devices.Count == devicesBeforeStep.Count + 1)
            {
                var oldActive = ActiveLoginsOf(oldDevice.Id);
                var newActive = ActiveLoginsOf(devices.Last().Id);
                run.Check(oldActive == 0, $"[10] The OLD device was logged out on the server (its refresh token is revoked: {oldActive} active)");
                run.Check(newActive >= 1, $"[10] The NEW device is logged in ({newActive} active)");
            }

            run.Check(
                await _d.WaitConditionAsync("document.querySelector('[data-testid=server-chip]')?.dataset.status === 'on'", TimeSpan.FromSeconds(25)),
                "[10] The chip says \"Server is on\" with the new login");
            await NoSecretsOnPhoneAsync("[10]", CodeOf(y.PairingLink));

            await _d.RestartAppAsync();
            run.Check(await WaitSettingsAsync("home-user"), "[10] After closing and opening the app it is still logged in (the new login works)");
        }

        // 13. The "too many tries" messages, on the real phone: the pairing limit while logged in, then the login limit.
        private async Task Step13TooManyTriesAsync()
        {
            // The code is made first: making it needs a login, and the login limit is used up later.
            var code = await _api!.MakeCodeAsync(token);
            var burnedPair = await _api.UseUpPairingTriesAsync(token);
            run.Check(
                burnedPair.Status == System.Net.HttpStatusCode.TooManyRequests && burnedPair.RetryAfterSeconds is >= 1 and <= 60 && burnedPair.Title == "Too many tries. Wait a minute and try again.",
                $"[13] The pairing limit is used up from this computer (429 after {burnedPair.Tries} tries, Retry-After {burnedPair.RetryAfterSeconds} s)");

            var devicesBefore = Devices(PairingApi.HelperDeviceName).Count;
            var asked = await ScanAsync(code.PairingLink, "B13a-pair-question");
            run.Check(asked.Kind == "question", $"[13] A good code on a phone that is logged in asks first ({asked})");
            await _d.TapAsync("[data-testid=confirm-ok]");
            await _d.WaitConditionAsync("document.querySelector('[data-testid=scan-error]') !== null", TimeSpan.FromSeconds(30)); // the page behind may show tabs while the answer is on its way
            var refused = await WaitOutcomeAsync(TimeSpan.FromSeconds(30), afterOk: true);
            run.Check(
                refused.Kind == "scan-error" && refused.Text == TooManyPairTriesText,
                $"[13] The server says 429: the app shows \"{TooManyPairTriesText}\" in a calm box ({refused})");
            run.Check(!refused.Text.Contains("not valid", StringComparison.OrdinalIgnoreCase) && !refused.Text.Contains("used", StringComparison.OrdinalIgnoreCase), "[13] It does not call the code bad or used");
            await _d.ShotAsync("B13b-pair-429");
            run.Check(
                Devices(PairingApi.HelperDeviceName).Count == devicesBefore && ActiveLoginsOf(Devices(PairingApi.HelperDeviceName).Last().Id) >= 1,
                "[13] The old login is untouched (no new device, still logged in)");
            await _d.TapAsync("[data-testid=connect-cancel]");
            run.Check(await WaitSettingsAsync("home-user"), "[13] The phone is still logged in after the refused pairing");

            var burnedLogin = await _api.UseUpLoginTriesAsync(token);
            run.Check(
                burnedLogin.Status == System.Net.HttpStatusCode.TooManyRequests && burnedLogin.RetryAfterSeconds is >= 1 and <= 60,
                $"[13] The login limit is used up from this computer (429 after {burnedLogin.Tries} tries, Retry-After {burnedLogin.RetryAfterSeconds} s)");

            await _d.TapAsync("[data-testid=logout]");
            run.Check(await _d.WaitAsync("server-name") && await _d.WaitConditionAsync("document.querySelector('form.login-form') !== null"), "[13] Log out leads to the Login screen");
            var devicesAtLogin = Devices(PairingApi.HelperDeviceName).Count;
            await _d.TypeAsync("#login-user-name", check._credentials.UserName);
            await _d.FillPasswordAsync(check._credentials.Password);
            await _d.TapAsync("form.login-form button[type=submit]");
            var shown = await _d.WaitConditionAsync("(document.querySelector('.login-form .error-box')?.innerText ?? '') !== ''", TimeSpan.FromSeconds(20));
            var text = shown ? (await _d.Page.EvalOnSelectorAsync<string>(".login-form .error-box", "e => e.innerText")).Trim() : "(nothing)";
            run.Check(text == TooManyLoginTriesText, $"[13] The right password, but the server says 429: the Login screen shows \"{TooManyLoginTriesText}\" (it shows \"{text}\")");
            run.Check(!text.Contains("Wrong", StringComparison.OrdinalIgnoreCase), "[13] It does not say \"wrong password\"");
            await _d.CloseOtherWindowAsync("13-login");
            await _d.ShotAsync("B13c-login-429");
            run.Check(Devices(PairingApi.HelperDeviceName).Count == devicesAtLogin, "[13] No login was made on the server");
        }

        // ---------------------------------------------------------------------------------------------------------------
        // helpers: scanning
        // ---------------------------------------------------------------------------------------------------------------

        /// <summary>What the page showed after a scan: where the app is, and its text.</summary>
        private sealed record Outcome(string Kind, string Text)
        {
            public override string ToString() => Kind == "" ? "the app showed nothing new" : $"{Kind}: \"{Text}\"";
        }

        /// <summary>Brings the app to the Connect screen (from Login, or from Settings), writes the text into the scan file and taps "Scan QR code" with a real finger.</summary>
        private async Task<Outcome> ScanAsync(string text, string shot)
        {
            if (!await OnConnectAsync())
            {
                throw new VisualCheckException("The app could not be brought to the Connect screen.");
            }

            await app.WriteScanFileAsync(text, token);
            await _d.TapAsync("[data-testid=scan-button]");

            // The app deletes the file when it "scans" it: when it is gone, the tap worked and the app has the text.
            var used = false;
            for (var i = 0; i < 40 && !used; i++)
            {
                await Task.Delay(250, token);
                used = !await app.ScanFileExistsAsync(token);
            }

            run.Check(used, $"[scan] The app took the text from the scan file ({shot})");
            await Task.Delay(400, token);
            var outcome = await WaitOutcomeAsync(TimeSpan.FromSeconds(25));
            await _d.ShotAsync(shot);
            return outcome;
        }

        private async Task<bool> OnConnectAsync()
        {
            if (await _d.ExistsAsync("scan-button"))
            {
                return true;
            }

            if (!await _d.ExistsAsync("change-server"))
            {
                if (!await _d.WaitAsync("tab-settings", 10))
                {
                    return false;
                }

                await _d.OpenTabAsync("settings");
            }

            await _d.TapAsync("[data-testid=change-server]");
            return await _d.WaitAsync("scan-button", 15);
        }

        /// <summary>Reads where the app is: a question, the Login notice, a scan error or note on Connect, or the tabs (Photos).</summary>
        private async Task<Outcome> WaitOutcomeAsync(TimeSpan limit, bool afterOk = false)
        {
            const string Script = """
                () => {
                  const q = id => document.querySelector('[data-testid=' + id + ']');
                  const text = id => (q(id)?.innerText ?? '').trim();
                  if (q('confirm-title')) return 'question|' + text('confirm-title');
                  if (q('login-notice')) return 'login-notice|' + text('login-notice');
                  if (q('scan-error')) return 'scan-error|' + text('scan-error');
                  if (q('scan-note')) return 'scan-note|' + text('scan-note');
                  if (q('tab-settings')) return 'tabs|';
                  return '';
                }
                """;
            var stopAt = DateTime.UtcNow + limit;
            var seen = "";
            while (DateTime.UtcNow < stopAt)
            {
                seen = await _d.Page.EvaluateAsync<string>(Script);
                // After "OK" the dialog is still on the page for a moment: that is not the answer yet.
                if (seen != "" && !(afterOk && seen.StartsWith("question|", StringComparison.Ordinal)))
                {
                    break;
                }

                await Task.Delay(300, token);
            }

            var parts = seen.Split('|', 2);
            return new Outcome(parts[0], parts.Length > 1 ? parts[1] : "");
        }

        private async Task<bool> WaitSettingsAsync(string testId)
        {
            if (!await _d.WaitAsync("tab-settings", 20))
            {
                return false;
            }

            if (!await _d.ExistsAsync("home-title"))
            {
                await _d.OpenTabAsync("settings");
            }

            return await _d.WaitAsync(testId, 20);
        }

        /// <summary>The app's saved files hold no token, no password and not the pairing code (and the scan file is gone).</summary>
        private async Task NoSecretsOnPhoneAsync(string step, string code)
        {
            var files = await app.ReadAppFilesAsync(token);
            // Tokens and the password: FindSecrets. The code is looked for as plain text in every file, like a password would be.
            var problems = PhoneInput.FindSecrets(files, check._credentials.Password).ToList();
            problems.AddRange(files
                .Where(file => System.Text.Encoding.UTF8.GetString(file.Value).Contains(code, StringComparison.Ordinal))
                .Select(file => $"{file.Key} holds the pairing code"));
            problems.AddRange(files.Keys.Where(name => name.EndsWith(PhoneInput.ScanFileName, StringComparison.Ordinal)).Select(name => $"{name} (the scan file) is still there"));

            run.Check(problems.Count == 0, $"{step} The app's {files.Count} saved file(s) hold no token, no password, no pairing code, and no scan file");
            foreach (var problem in problems)
            {
                run.Note(problem);
            }
        }

        // ---------------------------------------------------------------------------------------------------------------
        // helpers: the server's side
        // ---------------------------------------------------------------------------------------------------------------

        // Every request of the server's log except the app's own background calls (BackgroundRequests: the "Server is on" polling and the login renewal), which run
        // 30 seconds by itself and once made "nothing was sent" fail in the 4.3 gate. Anything a scan sends is not one of those.
        // The server's own log lines (with the clock time) of every request except those status polls.
        private List<string> NonStatusLines() => _server!.ReadLog()
            .Where(line => line.Contains("HTTP ", StringComparison.Ordinal) && line.Contains(" responded ", StringComparison.Ordinal)
                           && !BackgroundRequests.IsBackground(line))
            .ToList();

        // "Nothing was sent": and when it was, say exactly which request (method, path, time) and when the scan began and ended.
        private void CheckNothingSent(int linesBefore, DateTime scanStarted, string text)
        {
            var now = NonStatusLines();
            var added = now.Skip(linesBefore).ToList();
            run.Check(added.Count == 0, text);
            if (added.Count > 0)
            {
                run.Note($"   scan began {scanStarted:HH:mm:ss.fff}, checked {DateTime.Now:HH:mm:ss.fff}; the server logged {added.Count} new request(s):");
                foreach (var line in added)
                {
                    run.Note("   server log: " + line.Trim());
                }
            }
        }

        private int PairRequests() => _server!.RequestLines().Count(line => line == "POST /api/v1/devices/pair");

        /// <summary>The phone's devices on the server, oldest first, without the helper's own and without the web page's ("Web: ...").</summary>
        private List<(Guid Id, string Name)> Devices(string helperName) =>
            CopyDatabase.Query(_copy!, "SELECT Id, Name FROM Devices ORDER BY CreatedAtUtc", reader => (Id: Guid.Parse(reader.GetString(0)), Name: reader.GetString(1)))
                .Where(device => PairingCheck.IsPhoneDevice(device.Name, helperName)).ToList();

        private int ActiveLogins(string helperName) => Devices(helperName).Sum(device => ActiveLoginsOf(device.Id));

        private int ActiveLoginsOf(Guid deviceId) =>
            (int)CopyDatabase.Scalar(_copy!, "SELECT COUNT(*) FROM RefreshTokens WHERE DeviceId = @id AND RevokedUtc IS NULL", ("@id", deviceId.ToString().ToUpperInvariant()));

        private static string QrText(string address, string serverId32, string code) => $"{address}/pair#v=1&id={serverId32}&code={code}";

        private static string RandomCode() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        // ---------------------------------------------------------------------------------------------------------------
        // clean-up
        // ---------------------------------------------------------------------------------------------------------------

        public async Task TryExplainAsync(string shot)
        {
            try
            {
                if (_d.HasPage)
                {
                    await _d.ShotAsync(shot);
                    var text = await _d.Page.EvaluateAsync<string>("() => document.body.innerText");
                    run.Note($"the page says: {text.Replace('\n', '|')[..Math.Min(300, text.Length)]}");
                }

                run.Note($"the server saw last: {string.Join(" | ", _server!.RequestLines().TakeLast(6))}");
            }
            catch (Exception ex) when (ex is VisualCheckException or PlaywrightException or NullReferenceException or InvalidOperationException)
            {
                run.Note($"the page could not be read: {ex.Message.Split('\n')[0]}");
            }
        }

        public async Task CleanUpAsync(string? oldStayAwake, string? oldDnd)
        {
            // Whatever happened: leave the phone clean, and this computer without servers, links or folders.
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var cleanup = limit.Token;

            await TryAsync(async () =>
            {
                if (_web is not null)
                {
                    await _web.CloseAsync();
                }
            });
            await TryAsync(async () =>
            {
                await _d.CloseViewAsync();
                await app.StopAsync(cleanup);
                await app.DeleteScanFileAsync(cleanup);
                await app.ClearSavedSettingsAsync(cleanup);
                run.Check(true, "[12] The phone is clean again: the scan file and the app's saved server address and login are deleted");
            });
            await TryAsync(async () =>
            {
                await _d.StartAppAsync();
                run.Check(await _d.WaitAsync("connect-title"), "[12] The app starts on the Connect screen: no server, not logged in");
                var files = await app.ReadAppFilesAsync(cleanup);
                var left = PhoneInput.FindSecrets(files, check._credentials.Password);
                var traces = files.Where(file => file.Key.EndsWith(PhoneInput.ScanFileName, StringComparison.Ordinal) || System.Text.Encoding.UTF8.GetString(file.Value).Contains("127.0.0.1", StringComparison.Ordinal)).Select(file => file.Key).ToList();
                run.Check(left.Count == 0 && traces.Count == 0, $"[12] The app's {files.Count} saved file(s) hold no login, no server address and no scan file");
                await _d.CloseViewAsync();
            });

            foreach (var port in _d.Links.ToList())
            {
                await TryAsync(() => _d.UnlinkAsync(port));
            }

            var remaining = "";
            await TryAsync(async () => remaining = await adb.RunAsync(["reverse", "--list"], cleanup));
            run.Check(!remaining.Contains($"tcp:{PhonePort}", StringComparison.Ordinal), "[12] No link between the phone and this computer is left (adb reverse --list)");

            _api?.Dispose();
            if (_server is not null)
            {
                await TryAsync(async () =>
                {
                    await _server.DisposeAsync();
                    run.Check(_server.ProcessGone && _server.PortFree && _server.FolderDeleted, "[12] The check's server is stopped, its port is free and its folder is deleted");
                });
            }

            _copy?.Delete();

            if (oldDnd is not null)
            {
                await TryAsync(async () =>
                {
                    await app.RestoreDoNotDisturbAsync(oldDnd, cleanup);
                    run.Check(true, "[12] The phone's Do Not Disturb mode is back as it was");
                });
            }

            if (oldStayAwake is not null)
            {
                await TryAsync(async () =>
                {
                    await app.RestoreStayAwakeAsync(oldStayAwake, cleanup);
                    run.Check(true, "[12] The phone's \"stay awake while plugged in\" setting is back as it was");
                });
            }
        }

        // Cleaning up must go on even when one part cannot be done (for example the phone was unplugged).
        private async Task TryAsync(Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (Exception ex) when (ex is VisualCheckException or PlaywrightException or IOException or HttpRequestException or OperationCanceledException or InvalidOperationException or TimeoutException)
            {
                run.Note($"clean-up step failed: {ex.Message.Split('\n')[0]}");
            }
        }
    }
}
