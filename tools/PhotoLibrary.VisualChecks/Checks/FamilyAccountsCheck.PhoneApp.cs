using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Microsoft.Playwright;
using PhotoLibrary.Contracts.Admin.Users;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Contracts.Invites;
using PhotoLibrary.VisualChecks.Accounts;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Part B of check 4.6 (task 4.6g): the family's accounts on the real phone. Every tap is a real finger tap, Back is the real Back key, the page
/// is read through the WebView debug link. No tool can show a picture to a real camera, so the check "scans" like check 3.5 does: it writes the
/// invite link into the Debug app's scan file (<c>run-as</c>, Debug builds only) and really taps "Scan QR code"; the app then runs the very same
/// code as after a camera scan.
/// <para>
/// Its own small server (a NEW empty library, temp folder prefix <c>4.6-</c>, <c>.devdata</c> is never opened) has ONE account: the admin
/// <c>check-admin</c>. Everybody else is made by the phone itself, from an invite. The invite links say <c>http://127.0.0.1:5999</c>
/// (<c>--PairingAddresses:0</c>); the phone's port 5999 leads to that server through <c>adb reverse</c>.
/// </para>
/// </summary>
public sealed partial class FamilyAccountsCheck
{
    private const int InvitePhonePort = 5999;
    private const string InviteAddress = "http://127.0.0.1:5999";


    private static bool Wants(string part) =>
        (Environment.GetEnvironmentVariable("PL_CHECK_46_PARTS") ?? "A,B").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Contains(part, StringComparer.OrdinalIgnoreCase);

    private async Task PartBAsync(string repoRoot, CancellationToken token)
    {
        var run = _run;
        run.Note("Part B: the phone");
        var adb = await Adb.ConnectAsync(Environment.GetEnvironmentVariable("ANDROID_HOME"), run.Device, token);
        var app = new PhoneApp(adb);
        run.Check(true, $"[phone] One phone is connected ({adb.Serial})");
        await PhoneAppCheck.WakeAndCheckUnlockedAsync(run, adb, token);

        var flow = new PhoneFlowB(run, adb, app, token);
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
    private sealed class PhoneFlowB(CheckRun run, Adb adb, PhoneApp app, CancellationToken token)
    {
        private const string MediaPath = "files/engine-test/media";
        private const string TurnedOffText = "This account is turned off. Ask the person who runs the server.";
        private const string AdminText = "This is the admin account. It is only for running the server on a computer. Log in with your own family account, or ask for an invite.";
        private const string NextStep = " Ask the person who runs the server for a new invite, then scan it.";

        private readonly DevCredentials _adminCredentials = DevCredentials.Create(CheckAccounts.AdminUserName, CheckAccounts.MadeUpPassword());
        private readonly DevCredentials _mia = DevCredentials.Create("check-mia", CheckAccounts.MadeUpPassword());
        private readonly string _miaNewPassword = CheckAccounts.MadeUpPassword();
        private readonly PhoneDriver _d = new(run, adb, app, DevCredentials.Create("check-mia", "unused"), token);
        private StorageCopy? _copy;
        private CopyServer? _server;
        private Guid _miaId;
        private InviteCreatedResponse? _secondInvite;

        private Uri Server => _server!.Address;

        // ---------------------------------------------------------------------------------------------------------------
        // the server and the admin's calls (from this computer)
        // ---------------------------------------------------------------------------------------------------------------

        public async Task StartServerAsync(string repoRoot)
        {
            _copy = StorageCopy.CreateEmpty(StorageCopy.DefaultParent, StorageCopy.PrefixOfCheck46);
            _server = await CopyServer.StartAsync(
                repoRoot, _copy,
                ["--PairingAddresses:0", InviteAddress, "--Auth:InviteAttemptsPerMinute", "1000", "--Auth:LoginAttemptsPerMinute", "1000"],
                token);
            using var http = new HttpClient { BaseAddress = Server };
            using (var setup = await http.PostAsJsonAsync(
                       "api/v1/setup", new SetupRequest { UserName = _adminCredentials.UserName, Password = _adminCredentials.Password, ServerName = ServerName }, token))
            {
                setup.EnsureSuccessStatusCode();
            }

            await _d.LinkAsync(InvitePhonePort, Server.Port);
            run.Check(true, $"[phone] The check's own server is set up with ONE account, the admin (a small new library, nothing from .devdata); the phone's port {InvitePhonePort} leads to it (adb reverse)");
        }

        private async Task<HttpClient> AdminAsync()
        {
            var http = new HttpClient { BaseAddress = Server };
            await DevApi.LoginAsync(http, _adminCredentials, token);
            return http;
        }

        private async Task<InviteCreatedResponse> MakeInviteAsync(string label)
        {
            using var http = await AdminAsync();
            using var response = await http.PostAsJsonAsync("api/v1/admin/invites", new InviteCreateRequest { Label = label }, token);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<InviteCreatedResponse>(token))!;
        }

        private async Task<List<AdminUserItem>> UsersAsync()
        {
            using var http = await AdminAsync();
            return await http.GetFromJsonAsync<List<AdminUserItem>>("api/v1/admin/users", token) ?? [];
        }

        private async Task<InviteListItem?> InviteStateAsync(Guid id)
        {
            using var http = await AdminAsync();
            return (await http.GetFromJsonAsync<List<InviteListItem>>("api/v1/admin/invites", token))?.FirstOrDefault(i => i.Id == id);
        }

        private async Task<HttpStatusCode> AdminPostAsync(string path)
        {
            using var http = await AdminAsync();
            using var response = await http.PostAsync(path, null, token);
            return response.StatusCode;
        }

        private int AcceptRequests() => _server!.RequestLines().Count(line => line == "POST /api/v1/invites/accept");

        private int PeekRequests() => _server!.RequestLines().Count(line => line == "POST /api/v1/invites/peek");

        // ---------------------------------------------------------------------------------------------------------------
        // the steps
        // ---------------------------------------------------------------------------------------------------------------

        public async Task RunAsync()
        {
            await StepB1FreshAppAsync();
            var first = await MakeInviteAsync("check Mia");
            if (!await StepB2CreateScreenAsync(first))
            {
                return;
            }

            await StepB3FormMistakesAsync();
            await StepB4ServerWordsAsync(first);
            if (!await StepB5CreateAsync(first))
            {
                return;
            }

            await StepB6BackupAsync();
            await StepB7ScanWhileLoggedInAsync(first);
            await StepB8AdminOnThePhoneAsync();
            await StepB9DeadInvitesAsync(first);
            await StepB10TurnedOffWhileOpenAsync();
            await StepB11ChangePasswordAsync();
            await StepB12SignOutAllAsync();

            var errorBar = await _d.Page.EvaluateAsync<bool>("() => { const bar = document.getElementById('blazor-error-ui'); return !!bar && getComputedStyle(bar).display !== 'none'; }");
            run.Check(!errorBar, "[phone] Blazor's error bar (#blazor-error-ui) is not shown");
            run.Check(_d.ConsoleProblems.Count == 0, $"[phone] The app's page printed no console error or warning ({_d.ConsoleProblems.Count})");
            foreach (var problem in _d.ConsoleProblems.Take(5))
            {
                run.Note(problem);
            }
        }

        // B1. A fresh install: the project's version and code, the Connect screen.
        private async Task StepB1FreshAppAsync()
        {
            var package = await adb.RunAsync(["shell", "dumpsys", "package", PhoneApp.PackageId], token);
            var code = System.Text.RegularExpressions.Regex.Match(package, @"versionCode=(\d+)");
            var info = await app.PackageInfoAsync(token);
            var repoRoot = TempServer.FindRepoRoot(AppContext.BaseDirectory);
            var (wantedName, wantedCode) = (Windows.ReleaseFiles.ReadAppDisplayVersion(repoRoot), Windows.ReleaseFiles.ReadAppVersionCode(repoRoot));
            run.Check(code.Success && code.Groups[1].Value == wantedCode && info.VersionName == wantedName, $"[B1] The installed app is version {info.VersionName}, version code {code.Groups[1].Value} (must be {wantedName} / {wantedCode})");
            await app.DeleteScanFileAsync(token);
            await _d.StopAndClearAsync();
            await _d.StartAppAsync();
            run.Check(await _d.WaitAsync("connect-title"), "[B1] A first start shows the Connect screen");
            await _d.ShotAsync("B1-connect");
        }

        // B2. Scan the invite: the "Create your account" screen, with the server's name and the password rule. The code is not on the page.
        private async Task<bool> StepB2CreateScreenAsync(InviteCreatedResponse invite)
        {
            var peeks = PeekRequests();
            var outcome = await ScanAsync(invite.InviteLink, "B2-create-account");
            run.Check(outcome.Kind == "create", $"[B2] Scanning an invite opens the \"Create your account\" screen ({outcome})");
            if (outcome.Kind != "create")
            {
                return false;
            }

            run.Check(await _d.TextAsync("create-title") == "Create your account", "[B2] The title is \"Create your account\"");
            run.Check(string.Equals((await _d.TextAsync("create-server-name")).Trim(), ServerName, StringComparison.OrdinalIgnoreCase), $"[B2] The screen names the server (\"{ServerName}\")");
            run.Check(await _d.TextAsync("create-password-hint") == "At least 8 characters.", "[B2] The password rule is shown (\"At least 8 characters.\")");
            run.Check(PeekRequests() == peeks + 1 && AcceptRequests() == 0, "[B2] The app asked the server once \"is this invite good?\" and made no account yet");
            var code = CheckAccounts.CodeOf(invite.InviteLink);
            var page = await _d.Page.EvaluateAsync<string>("() => document.body.innerText + ' ' + location.href");
            run.Check(!page.Contains(code, StringComparison.Ordinal), "[B2] The invite code is not on the page and not in its address");
            run.Check(await _d.Page.EvaluateAsync<bool>("() => document.querySelectorAll('input[type=password]').length === 2"), "[B2] Two password boxes (password and password again)");
            await NoSecretsOnPhoneAsync("[B2]", code, _mia.Password);
            return true;
        }

        // B3. The mistakes the app sees itself are said before anything is sent.
        private async Task StepB3FormMistakesAsync()
        {
            var accepts = AcceptRequests();
            await TapAsync("[data-testid=create-submit]");
            var empty = await WaitTextAsync("create-name-error", 10);
            run.Check(empty == "Type the name you want to use.", $"[B3] Nothing typed: \"{empty}\"");

            await _d.TypeAsync("[data-testid=create-name]", _mia.UserName);
            await FillAsync("[data-testid=create-password]", "a good password 1");
            await FillAsync("[data-testid=create-password-again]", "another password 2");
            await TapAsync("[data-testid=create-submit]");
            var differ = await WaitTextAsync("create-password-error", 10, "The two passwords are not the same.");
            run.Check(differ == "The two passwords are not the same.", $"[B3] Two different passwords: \"{differ}\"");

            await FillAsync("[data-testid=create-password]", "short");
            await FillAsync("[data-testid=create-password-again]", "short");
            await TapAsync("[data-testid=create-submit]");
            var shortText = await WaitTextAsync("create-password-error", 10, "The password must be at least 8 characters.");
            run.Check(shortText == "The password must be at least 8 characters.", $"[B3] A short password: \"{shortText}\"");
            await _d.ShotAsync("B3-form-mistakes");
            run.Check(AcceptRequests() == accepts, "[B3] The server got no accept request for any of these (the app said it itself)");
        }

        // B4. The words of the SERVER for a name it refuses: the admin's name, and a name too close to another account.
        private async Task StepB4ServerWordsAsync(InviteCreatedResponse invite)
        {
            // A member whose folder name another name would share: "anna_b" and "Anna B".
            using (var anonymous = new HttpClient { BaseAddress = Server })
            {
                await CheckAccounts.AddMemberAsync(anonymous, _adminCredentials, DevCredentials.Create("anna_b", CheckAccounts.MadeUpPassword()), token);
            }

            var code = CheckAccounts.CodeOf(invite.InviteLink);
            foreach (var (name, shot) in new[] { (CheckAccounts.AdminUserName, "B4a-admin-name"), ("Anna B", "B4b-too-close") })
            {
                var theirWords = await ServerWordsForNameAsync(code, name);
                await _d.TypeAsync("[data-testid=create-name]", name);
                await FillAsync("[data-testid=create-password]", "a good password 1");
                await FillAsync("[data-testid=create-password-again]", "a good password 1");
                await TapAsync("[data-testid=create-submit]");
                var shown = await WaitTextAsync("create-name-error", 15, theirWords);
                run.Check(shown.Length > 0 && shown == theirWords, $"[B4] The name \"{name}\" is refused with the server's own words: \"{shown}\"");
                await _d.ShotAsync(shot);
            }

            var state = await InviteStateAsync(invite.Id);
            run.Check(state?.State == InviteStates.Waiting, $"[B4] A refused name does not use the invite up (it is still \"{state?.State}\")");
        }

        // What the server itself says for a name (the same call the phone makes; a refused name leaves the invite unused).
        private async Task<string> ServerWordsForNameAsync(string code, string name)
        {
            using var http = new HttpClient { BaseAddress = Server };
            using var response = await http.PostAsJsonAsync(
                "api/v1/invites/accept",
                new InviteAcceptRequest { Code = code, UserName = name, Password = "a good password 1", DeviceName = "words" },
                token);
            var raw = await response.Content.ReadAsStringAsync(token);
            if (!raw.Contains("userName", StringComparison.Ordinal)) { run.Note($"server answer for \"{name}\": {(int)response.StatusCode} {raw}"); }
            var body = System.Text.Json.JsonDocument.Parse(raw).RootElement;
            return body.TryGetProperty("errors", out var errors) && errors.TryGetProperty("userName", out var list) ? list[0].GetString() ?? "" : "";
        }

        // B5. The real keyboard types the name, the page fills the passwords, a real tap makes the account.
        private async Task<bool> StepB5CreateAsync(InviteCreatedResponse invite)
        {
            await _d.TypeAsync("[data-testid=create-name]", _mia.UserName);
            await FillAsync("[data-testid=create-password]", _mia.Password);
            await FillAsync("[data-testid=create-password-again]", _mia.Password);
            await TapAsync("[data-testid=create-submit]");
            var reached = await _d.WaitAsync("tab-settings", 40);
            run.Check(reached, "[B5] \"Create account\" logs the phone in: the app shows the tabs");
            if (!reached)
            {
                return false;
            }

            await _d.CloseOtherWindowAsync("B5-create");
            run.Check(await _d.OpenTabAsync("settings") && await _d.WaitAsync("home-user"), "[B5] Settings shows who is logged in");
            run.Check((await _d.TextAsync("home-user")).Contains(_mia.UserName, StringComparison.Ordinal), $"[B5] Settings says \"Logged in as {_mia.UserName}\"");
            await _d.ShotAsync("B5-settings");

            var users = await UsersAsync();
            var mia = users.FirstOrDefault(u => u.UserName == _mia.UserName);
            _miaId = mia?.Id ?? Guid.Empty;
            run.Check(mia is not null && mia.Role == Roles.User, $"[B5] The server has the new account as a normal member (role {mia?.Role})");
            run.Check(users.Count(u => u.Role == Roles.Admin) == 1, "[B5] There is still exactly one admin");
            var state = await InviteStateAsync(invite.Id);
            run.Check(state is { State: InviteStates.Used } && state.UsedByUserName == _mia.UserName, $"[B5] The admin's invite list says \"Used by {state?.UsedByUserName}\"");
            run.Check(mia?.PhoneCount == 1, $"[B5] The member has exactly one phone ({mia?.PhoneCount})");

            using var memberHttp = new HttpClient { BaseAddress = Server };
            var memberApi = await DevApi.LoginAsync(memberHttp, _mia, token);
            run.Check((await memberApi.GetMonthsAsync(token)).Count == 0, "[B5] The new member's library is empty");
            await _d.OpenTabAsync("photos");
            await _d.ShotAsync("B5-photos-empty");
            await NoSecretsOnPhoneAsync("[B5]", CheckAccounts.CodeOf(invite.InviteLink), _mia.Password);
            return true;
        }

        // B6. A backup of two pictures goes into THAT member's folder (the Debug engine page runs the real engine for the logged-in account).
        private async Task StepB6BackupAsync()
        {
            var folder = Directory.CreateDirectory(Path.Combine(_copy!.Folder, "phone-pictures")).FullName;
            var files = new[] { "Mia-Garden-01.jpg", "Mia-Garden-02.jpg" }
                .Select((name, i) => ScreenFitLibrary.MakePicture(folder, name, 10 + i, 400, 300)).ToList();

            await _d.Page.EvaluateAsync("() => Blazor.navigateTo('engine-test')");
            run.Check(await _d.WaitAsync("engine-status", 30), "[B6] The Debug backup page opened");
            await PushAsync(files);
            await Task.Delay(500, token);
            await _d.Page.EvaluateAsync("() => window.scrollTo(0, 0)");
            await _d.TapAsync("[data-testid=engine-run]");

            string kind = "", backedUp = "";
            var stop = DateTime.UtcNow.AddMinutes(3);
            while (DateTime.UtcNow < stop)
            {
                (kind, backedUp) = await ReadEngineAsync();
                if (kind.Length > 0)
                {
                    break;
                }

                await Task.Delay(1000, token);
            }

            run.Check(kind == "Complete" && backedUp == "2", $"[B6] The backup run ended with \"Complete\" and 2 items backed up (result {kind}, backed up {backedUp})");
            await _d.ShotAsync("B6-backup");

            var library = Path.Combine(_copy.StorageRoot, "library");
            var folders = Directory.Exists(library) ? Directory.GetDirectories(library).Select(f => Path.GetFileName(f)).ToList() : [];
            var miaFolder = Path.Combine(library, "check-mia");
            var inMia = Directory.Exists(miaFolder) ? Directory.GetFiles(miaFolder, "*", SearchOption.AllDirectories).Length : 0;
            run.Check(folders.SequenceEqual(["check-mia"]) && inMia == 2, $"[B6] The two originals are in the folder of check-mia, and no other folder exists (folders: {string.Join(", ", folders)}; files in check-mia: {inMia})");
            var owned = CopyDatabase.Scalar(_copy, "SELECT COUNT(*) FROM Assets WHERE OwnerId = @id", ("@id", _miaId.ToString().ToUpperInvariant()));
            var all = CopyDatabase.Scalar(_copy, "SELECT COUNT(*) FROM Assets");
            run.Check(owned == 2 && all == 2, $"[B6] The server's list has 2 items, both owned by the new member ({owned} of {all})");

            using var http = new HttpClient { BaseAddress = Server };
            var api = await DevApi.LoginAsync(http, _mia, token);
            run.Check((await api.GetMonthsAsync(token)).Count >= 1, "[B6] The member sees the backed-up photos in the timeline");
            using var admin = await AdminAsync();
            using var forbidden = await admin.GetAsync("api/v1/timeline/buckets", token);
            run.Check(forbidden.StatusCode == HttpStatusCode.Forbidden, $"[B6] The admin cannot read the timeline ({(int)forbidden.StatusCode})");

            await _d.Page.EvaluateAsync("() => Blazor.navigateTo('settings')");
            run.Check(await _d.WaitAsync("home-title", 20), "[B6] Back to Settings");
        }

        // B7. Scanning an invite while logged in: the question; Cancel changes nothing; "Log out and continue" with a dead invite keeps the login.
        private async Task StepB7ScanWhileLoggedInAsync(InviteCreatedResponse used)
        {
            var phonesBefore = (await UsersAsync()).First(x => x.UserName == _mia.UserName).PhoneCount;
            var second = await MakeInviteAsync("check second");
            _secondInvite = second;
            var peeks = PeekRequests();
            var question = await ScanAsync(second.InviteLink, "B7a-question");
            run.Check(
                question.Kind == "question" && await _d.TextAsync("confirm-title") == "Make a new account on this phone?"
                    && (await _d.TextAsync("confirm-message")).Contains("logged out", StringComparison.Ordinal),
                $"[B7] Scanning while logged in asks \"Make a new account on this phone?\" ({question})");
            await _d.TapAsync("[data-testid=confirm-cancel]");
            run.Check(await _d.WaitConditionAsync("document.querySelector('[data-testid=confirm-title]') === null"), "[B7] Cancel closes the question");
            run.Check(PeekRequests() == peeks && (await InviteStateAsync(second.Id))?.State == InviteStates.Waiting, "[B7] Cancel changed nothing: the invite was not even looked at");
            await _d.TapAsync("[data-testid=connect-cancel]");
            run.Check(await WaitSettingsAsync("home-user"), "[B7] After Cancel the phone is still logged in");

            // The old invite (already used) after "Log out and continue": refused, and the old login and address stay.
            var asked = await ScanAsync(used.InviteLink, "B7b-question-used");
            run.Check(asked.Kind == "question", $"[B7] A used invite on a logged-in phone asks first too ({asked})");
            await _d.TapAsync("[data-testid=confirm-ok]");
            var refused = await WaitOutcomeAsync(TimeSpan.FromSeconds(30), afterOk: true);
            run.Check(
                refused.Kind == "scan-error" && refused.Text == "This invite was already used." + NextStep,
                $"[B7] The used invite is refused calmly, with the next step ({refused})");
            await _d.ShotAsync("B7c-used");
            await _d.TapAsync("[data-testid=connect-cancel]");
            run.Check(await WaitSettingsAsync("home-user") && (await _d.TextAsync("home-user")).Contains(_mia.UserName, StringComparison.Ordinal), "[B7] The old login stayed: Settings still shows check-mia");
            var users = await UsersAsync();
            var phonesAfter = users.First(u => u.UserName == _mia.UserName).PhoneCount;
            run.Check(phonesAfter == phonesBefore, $"[B7] The member has the same number of logins as before ({phonesBefore} and {phonesAfter}): nothing was logged out");
        }

        // B8. The admin's right password on the phone: the clear message, no token on the phone, no device on the server.
        private async Task StepB8AdminOnThePhoneAsync()
        {
            await _d.TapAsync("[data-testid=logout]");
            run.Check(await _d.WaitAsync("server-name") && await _d.WaitConditionAsync("document.querySelector('form.login-form') !== null"), "[B8] Log out leads to the Login screen");
            var devices = CopyDatabase.Scalar(_copy!, "SELECT COUNT(*) FROM Devices");

            await _d.TypeAsync("#login-user-name", _adminCredentials.UserName);
            await _d.FillPasswordAsync(_adminCredentials.Password);
            await _d.TapAsync("form.login-form button[type=submit]");
            var text = await WaitLoginErrorAsync();
            run.Check(text == AdminText, $"[B8] The admin's right password on the phone: \"{text}\"");
            await _d.CloseOtherWindowAsync("B8-admin");
            await _d.ShotAsync("B8-admin-on-phone");
            run.Check(CopyDatabase.Scalar(_copy!, "SELECT COUNT(*) FROM Devices") == devices, "[B8] The server made no device and no login for the admin");
            await NoSecretsOnPhoneAsync("[B8]", "", _adminCredentials.Password);
            run.Check(await _d.ExistsAsync("server-name") && !await _d.ExistsAsync("tab-photos"), "[B8] The phone stays on the Login screen");
        }

        // B9. Used (the first invite), expired (the end time of the second is set back) and cancelled (a third) invites on a phone that is not logged in.
        private async Task StepB9DeadInvitesAsync(InviteCreatedResponse used)
        {
            var accounts = CopyDatabase.Scalar(_copy!, "SELECT COUNT(*) FROM AspNetUsers");
            var u = await ScanAsync(used.InviteLink, "B9a-used");
            run.Check(u.Kind == "scan-error" && u.Text == "This invite was already used." + NextStep, $"[B9] A used invite: \"{u.Text}\"");

            CopyDatabase.Execute(_copy!, "UPDATE Invites SET ExpiresAtUtc = @past WHERE Id = @id",
                ("@past", "2020-01-01 00:00:00+00:00"), ("@id", _secondInvite!.Id.ToString().ToUpperInvariant()));
            var e = await ScanAsync(_secondInvite.InviteLink, "B9b-expired");
            run.Check(e.Kind == "scan-error" && e.Text == "This invite has expired." + NextStep, $"[B9] An expired invite: \"{e.Text}\"");

            var third = await MakeInviteAsync("check third");
            using (var admin = await AdminAsync())
            {
                using var cancel = await admin.DeleteAsync($"api/v1/admin/invites/{third.Id}", token);
                run.Check(cancel.StatusCode == HttpStatusCode.NoContent, "[B9] The admin cancels the third invite");
            }

            var c = await ScanAsync(third.InviteLink, "B9c-cancelled");
            run.Check(c.Kind == "scan-error" && c.Text == "This invite was cancelled." + NextStep, $"[B9] A cancelled invite: \"{c.Text}\"");
            run.Check(await _d.ExistsAsync("connect-title") && !await _d.ExistsAsync("create-title"), "[B9] The app stays on Connect for all three");
            run.Check(CopyDatabase.Scalar(_copy!, "SELECT COUNT(*) FROM AspNetUsers") == accounts, "[B9] No account was made by a dead invite");
        }

        // B10. The member is turned off while the app is open: the next request takes the app to Login with the "turned off" words.
        private async Task StepB10TurnedOffWhileOpenAsync()
        {
            if (!await _d.ExistsAsync("server-name"))
            {
                await _d.TapAsync("[data-testid=connect-cancel]"); // from Connect back to Login
                await _d.WaitConditionAsync("document.querySelector('#login-user-name') !== null", TimeSpan.FromSeconds(15));
            }

            await LoginAsync(_mia.Password);
            run.Check(await _d.WaitAsync("tab-settings", 40), "[B10] The member logs in on the phone with the name and the password");
            await _d.CloseOtherWindowAsync("B10-login");
            await _d.OpenTabAsync("photos");

            run.Check(await AdminPostAsync($"api/v1/admin/users/{_miaId}/disable") == HttpStatusCode.NoContent, "[B10] The admin turns the account off");
            await _d.TapAsync("[data-testid=tab-trash]"); // a page that asks the server: its refused request ends the login
            var onLogin = await _d.WaitConditionAsync("document.querySelector('form.login-form') !== null", TimeSpan.FromSeconds(60));
            run.Check(onLogin, "[B10] The app goes to the Login screen by itself");
            var notice = onLogin ? await WaitTextAsync("login-notice", 10) : "";
            run.Check(notice == TurnedOffText, $"[B10] Login says: \"{notice}\"");
            await _d.ShotAsync("B10-turned-off");
            await NoSecretsOnPhoneAsync("[B10]", "", _mia.Password);

            // The right password while it is off: the same words, no login.
            await LoginAsync(_mia.Password);
            var again = await WaitLoginErrorAsync();
            run.Check(again == TurnedOffText, $"[B10] The right password of a turned-off account: \"{again}\"");
            await _d.CloseOtherWindowAsync("B10-off-login");

            run.Check(await AdminPostAsync($"api/v1/admin/users/{_miaId}/enable") == HttpStatusCode.NoContent, "[B10] The admin turns the account on again");
            await LoginAsync(_mia.Password);
            run.Check(await _d.WaitAsync("tab-settings", 40), "[B10] After \"on\" the member logs in again");
            await _d.CloseOtherWindowAsync("B10-on-login");
        }

        // B11. "Change password" in Settings: the old password stops working, the phone stays logged in, the member's other login is signed out.
        private async Task StepB11ChangePasswordAsync()
        {
            using var other = new HttpClient { BaseAddress = Server };
            using var otherLogin = await other.PostAsJsonAsync("api/v1/auth/login", new LoginRequest { UserName = _mia.UserName, Password = _mia.Password, DeviceName = "Other browser" }, token);
            var otherTokens = (await otherLogin.Content.ReadFromJsonAsync<TokenResponse>(token))!;

            await _d.OpenTabAsync("settings");
            await TapAsync("[data-testid=change-password]");
            run.Check(await _d.WaitAsync("password-title", 15), "[B11] Settings has \"Change password\" and it opens the screen");
            await _d.ShotAsync("B11a-change-password");

            // A wrong current password: the server's words.
            await FillAsync("#current-password", "not my password at all");
            await FillAsync("#new-password", _miaNewPassword);
            await FillAsync("#repeat-password", _miaNewPassword);
            await TapAsync("[data-testid=password-submit]");
            var wrong = await WaitTextAsync("current-error", 15);
            using var probe = new HttpClient { BaseAddress = Server };
            await DevApi.LoginAsync(probe, _mia, token); // the old password still works: nothing changed
            run.Check(wrong.Length > 0 && wrong != "(nothing)", $"[B11] A wrong current password: \"{wrong}\"");
            await _d.ShotAsync("B11b-wrong-current");

            await FillAsync("#current-password", _mia.Password);
            await FillAsync("#new-password", _miaNewPassword);
            await FillAsync("#repeat-password", _miaNewPassword);
            await TapAsync("[data-testid=password-submit]");
            var done = await WaitTextAsync("password-done", 20);
            run.Check(done == "Your password is changed. Your other phones and browsers are signed out.", $"[B11] The right current password: \"{done}\"");
            await _d.ShotAsync("B11c-changed");

            using var oldClient = new HttpClient { BaseAddress = Server };
            using var oldLogin = await oldClient.PostAsJsonAsync("api/v1/auth/login", new LoginRequest { UserName = _mia.UserName, Password = _mia.Password, DeviceName = "x" }, token);
            using var newClient = new HttpClient { BaseAddress = Server };
            using var newLogin = await newClient.PostAsJsonAsync("api/v1/auth/login", new LoginRequest { UserName = _mia.UserName, Password = _miaNewPassword, DeviceName = "x" }, token);
            run.Check(oldLogin.StatusCode == HttpStatusCode.Unauthorized && newLogin.IsSuccessStatusCode, $"[B11] The old password stops working ({(int)oldLogin.StatusCode}), the new one works ({(int)newLogin.StatusCode})");
            using var refresh = await other.PostAsJsonAsync("api/v1/auth/refresh", new RefreshRequest { RefreshToken = otherTokens.RefreshToken }, token);
            run.Check(refresh.StatusCode == HttpStatusCode.Unauthorized, $"[B11] The member's other login is signed out ({(int)refresh.StatusCode})");

            run.Check(
                await _d.OpenTabAsync("photos") && await _d.WaitConditionAsync("document.querySelector('[data-testid=server-chip]')?.dataset.status === 'on'", TimeSpan.FromSeconds(30)),
                "[B11] The phone stays logged in: Photos opens and the chip says \"Server is on\"");
            run.Check(await _d.OpenTabAsync("settings") && (await _d.TextAsync("home-user")).Contains(_mia.UserName, StringComparison.Ordinal), "[B11] Settings still shows check-mia");
            await TapAsync("[data-testid=change-password]");
            await _d.WaitAsync("password-title", 15);
            await _d.BackAsync();
            run.Check(await _d.WaitAsync("home-title", 10), "[B11] Back on \"Change password\" returns to Settings");
            await NoSecretsOnPhoneAsync("[B11]", "", _miaNewPassword);
        }

        // B12. "Sign out of all phones" by the admin: the app ends up on Login (no "turned off" words, the account is on).
        private async Task StepB12SignOutAllAsync()
        {
            run.Check(await AdminPostAsync($"api/v1/admin/users/{_miaId}/sign-out") == HttpStatusCode.OK, "[B12] The admin signs the member out of all phones");
            await _d.TapAsync("[data-testid=tab-trash]");
            var onLogin = await _d.WaitConditionAsync("document.querySelector('form.login-form') !== null", TimeSpan.FromSeconds(60));
            run.Check(onLogin, "[B12] The app goes to the Login screen by itself");
            run.Check(!await _d.ExistsAsync("login-notice"), "[B12] No \"turned off\" words (the account is on; only the phones were signed out)");
            await _d.ShotAsync("B12-signed-out");
            await LoginAsync(_miaNewPassword);
            run.Check(await _d.WaitAsync("tab-settings", 40), "[B12] Logging in again with the new password works");
            await _d.CloseOtherWindowAsync("B12-login");
        }

        // ---------------------------------------------------------------------------------------------------------------
        // helpers
        // ---------------------------------------------------------------------------------------------------------------

        private async Task TapAsync(string selector)
        {
            await _d.Page.EvalOnSelectorAsync(selector, "e => e.scrollIntoView({ block: 'center' })");
            await Task.Delay(250, token);
            await _d.TapAsync(selector);
        }

        // Fills a field through the page (a password never goes through adb or the keyboard), then closes the keyboard if it is open.
        private async Task FillAsync(string selector, string value)
        {
            await _d.Page.FillAsync(selector, value);
            await Task.Delay(300, token);
            if (await app.KeyboardShownAsync(token))
            {
                await app.PressKeysAsync(["KEYCODE_BACK"], token);
                await Task.Delay(600, token);
            }
        }

        private async Task LoginAsync(string password)
        {
            await _d.TypeAsync("#login-user-name", _mia.UserName);
            await _d.FillPasswordAsync(password);
            await _d.TapAsync("form.login-form button[type=submit]");
        }

        // An error box can still show the message of the tap before: wait for the wanted words first, then give what is really there.
        private async Task<string> WaitTextAsync(string testId, int seconds, string wanted)
        {
            var words = System.Text.Json.JsonSerializer.Serialize(wanted);
            await _d.WaitConditionAsync($"(document.querySelector('[data-testid={testId}]')?.innerText ?? '').trim() === {words}", TimeSpan.FromSeconds(seconds));
            return await WaitTextAsync(testId, 1);
        }

        private async Task<string> WaitTextAsync(string testId, int seconds) =>
            await _d.WaitAsync(testId, seconds) ? (await _d.TextAsync(testId)).Trim() : "(nothing)";

        private async Task<string> WaitLoginErrorAsync()
        {
            var shown = await _d.WaitConditionAsync("(document.querySelector('.login-form .error-box')?.innerText ?? '') !== ''", TimeSpan.FromSeconds(25));
            return shown ? (await _d.Page.EvalOnSelectorAsync<string>(".login-form .error-box", "e => e.innerText")).Trim() : "(nothing)";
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

        private async Task<(string Kind, string BackedUp)> ReadEngineAsync()
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    var read = await _d.Page.EvaluateAsync<string[]>(
                        "() => { const q = id => document.querySelector('[data-testid=' + id + ']'); return [q('engine-result')?.dataset.kind ?? '', q('engine-summary')?.dataset.backedUp ?? '']; }");
                    return (read[0], read[1]);
                }
                catch (PlaywrightException) when (attempt < 4)
                {
                    await Task.Delay(500, token);
                }
            }
        }

        private async Task PushAsync(IReadOnlyList<string> files)
        {
            const string share = "/data/local/tmp";
            var script = new System.Text.StringBuilder($"mkdir -p {MediaPath}; ");
            foreach (var file in files)
            {
                var name = Path.GetFileName(file);
                await adb.RunAsync(["push", file, $"{share}/pl46-{name}"], token);
                await adb.RunAsync(["shell", $"chmod 644 {share}/pl46-{name}"], token);
                script.Append(CultureInfo.InvariantCulture, $"cp {share}/pl46-{name} {MediaPath}/{name}; ");
            }

            await adb.RunAsync(["shell", $"run-as {PhoneApp.PackageId} sh -c '{script}true'"], token);
            await adb.RunAsync(["shell", $"rm -f {share}/pl46-*"], token);
            var listing = await adb.RunAsync(["shell", $"run-as {PhoneApp.PackageId} ls {MediaPath}"], token);
            var missing = files.Select(f => Path.GetFileName(f)).Where(name => !listing.Contains(name, StringComparison.Ordinal)).ToList();
            run.Check(missing.Count == 0, $"[B6] {files.Count} real pictures were copied into the app's test folder");
        }

        private sealed record Outcome(string Kind, string Text)
        {
            public override string ToString() => Kind == "" ? "the app showed nothing new" : $"{Kind}: \"{Text}\"";
        }

        /// <summary>Brings the app to the Connect screen, writes the text into the scan file and taps "Scan QR code" with a real finger.</summary>
        private async Task<Outcome> ScanAsync(string text, string shot)
        {
            if (!await OnConnectAsync())
            {
                throw new VisualCheckException("The app could not be brought to the Connect screen.");
            }

            await app.WriteScanFileAsync(text, token);
            await _d.TapAsync("[data-testid=scan-button]");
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

            if (await _d.ExistsAsync("change-server"))
            {
                await _d.TapAsync("[data-testid=change-server]");
                return await _d.WaitAsync("scan-button", 15);
            }

            if (!await _d.WaitAsync("tab-settings", 10))
            {
                return false;
            }

            await _d.OpenTabAsync("settings");
            await _d.TapAsync("[data-testid=change-server]");
            return await _d.WaitAsync("scan-button", 15);
        }

        private async Task<Outcome> WaitOutcomeAsync(TimeSpan limit, bool afterOk = false)
        {
            const string Script = """
                () => {
                  const q = id => document.querySelector('[data-testid=' + id + ']');
                  const text = id => (q(id)?.innerText ?? '').trim();
                  if (q('confirm-title')) return 'question|' + text('confirm-title');
                  if (q('create-title')) return 'create|' + text('create-title');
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
                if (seen != "" && !(afterOk && seen.StartsWith("question|", StringComparison.Ordinal)))
                {
                    break;
                }

                await Task.Delay(300, token);
            }

            var parts = seen.Split('|', 2);
            return new Outcome(parts[0], parts.Length > 1 ? parts[1] : "");
        }

        /// <summary>The app's saved files hold no token, no password, no invite code and no scan file.</summary>
        private async Task NoSecretsOnPhoneAsync(string step, string code, string password)
        {
            var files = await app.ReadAppFilesAsync(token);
            var problems = PhoneInput.FindSecrets(files, password).ToList();
            if (code.Length > 0)
            {
                problems.AddRange(files
                    .Where(file => System.Text.Encoding.UTF8.GetString(file.Value).Contains(code, StringComparison.Ordinal))
                    .Select(file => $"{file.Key} holds the invite code"));
            }

            problems.AddRange(files.Keys.Where(name => name.EndsWith(PhoneInput.ScanFileName, StringComparison.Ordinal)).Select(name => $"{name} (the scan file) is still there"));
            run.Check(problems.Count == 0, $"{step} The app's {files.Count} saved file(s) hold no token, no password, no invite code, and no scan file");
            foreach (var problem in problems)
            {
                run.Note(problem);
            }
        }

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
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var cleanup = limit.Token;

            await TryAsync(async () =>
            {
                await _d.CloseViewAsync();
                await app.StopAsync(cleanup);
                await app.DeleteScanFileAsync(cleanup);
                await adb.RunAsync(["shell", $"run-as {PhoneApp.PackageId} sh -c 'rm -rf files/engine-test; true'"], cleanup);
                await app.ClearSavedSettingsAsync(cleanup);
                run.Check(true, "[B13] The phone is clean again: the scan file, the test pictures and the app's saved server address and login are deleted");
            });
            await TryAsync(async () =>
            {
                await _d.StartAppAsync();
                run.Check(await _d.WaitAsync("connect-title"), "[B13] The app starts on the Connect screen: no server, not logged in");
                var files = await app.ReadAppFilesAsync(cleanup);
                var left = PhoneInput.FindSecrets(files, _mia.Password);
                var traces = files.Where(file => System.Text.Encoding.UTF8.GetString(file.Value).Contains("127.0.0.1", StringComparison.Ordinal)).Select(file => file.Key).ToList();
                run.Check(left.Count == 0 && traces.Count == 0, $"[B13] The app's {files.Count} saved file(s) hold no login and no server address");
                await _d.CloseViewAsync();
                await app.StopAsync(cleanup);
            });

            foreach (var port in _d.Links.ToList())
            {
                await TryAsync(() => _d.UnlinkAsync(port));
            }

            var remaining = "";
            await TryAsync(async () => remaining = await adb.RunAsync(["reverse", "--list"], cleanup));
            run.Check(!remaining.Contains($"tcp:{InvitePhonePort}", StringComparison.Ordinal), "[B13] No link between the phone and this computer is left (adb reverse --list)");

            if (_server is not null)
            {
                await TryAsync(async () =>
                {
                    await _server.DisposeAsync();
                    run.Check(_server.ProcessGone && _server.PortFree && _server.FolderDeleted, "[B13] The check's server is stopped, its port is free and its folder is deleted");
                });
            }

            _copy?.Delete();

            if (oldDnd is not null)
            {
                await TryAsync(async () =>
                {
                    await app.RestoreDoNotDisturbAsync(oldDnd, cleanup);
                    run.Check(true, "[B13] The phone's Do Not Disturb mode is back as it was");
                });
            }

            if (oldStayAwake is not null)
            {
                await TryAsync(async () =>
                {
                    await app.RestoreStayAwakeAsync(oldStayAwake, cleanup);
                    run.Check(true, "[B13] The phone's \"stay awake while plugged in\" setting is back as it was");
                });
            }
        }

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
